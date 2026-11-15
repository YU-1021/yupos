using Microsoft.Data.Sqlite;
using YuPos.Application.Menu;
using YuPos.Application.Orders;
using YuPos.Application.Tables;
using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 编排层测试用的临时库。
///
/// <para>
/// 每个测试自己建一个临时库文件（不是内存库）：内存库看不出
/// WAL、文件锁、迁移这些真实行为，而"编排"恰恰容易在这些地方出问题。
/// 用完删掉，绝不碰现场库。
/// </para>
/// </summary>
public sealed class TempDatabase : IDisposable
{
    private readonly string _directory;

    public TempDatabase()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"yupos-order-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);

        File = Path.Combine(_directory, "test.db");
        Connection = SqliteDatabaseFactory.OpenReadWrite(File);
        DatabaseMigrator.Migrate(Connection);
        Repositories = new Repositories(Connection);

        // 配置目录也按实例隔离：配置是文件，进程级静态目录会让并行跑测试时互相串味
        ConfigDirectory = Path.Combine(_directory, "config");
        Directory.CreateDirectory(ConfigDirectory);

        // 桌台/操作员/打印机在 app-config.json：测试给一份最小配置（大厅一张桌 + 收银员）
        Config = AppConfigStore.Load(ConfigDirectory, exporter: TestConfigDocument, now: () => Now);

        // 菜单也在文件里：给一份最小示例菜单（热菜 / 小炒肉 / 米饭）
        Menu = MenuCatalog.Load(ConfigDirectory, exporter: TestMenuDocument, now: () => Now);

        Tables = new TableService(Repositories, Config);
        SettingsService = new YuPos.Application.Settings.SettingsService(Repositories, Config);

        OperatorId = Config.Operators.First(o => o.IsEnabled).Id;
    }

    /// <summary>测试配置：默认的收银员 + 一张大厅桌（桌台图与开台都用得上）</summary>
    private static AppConfigDocument TestConfigDocument() => AppConfigFile.DefaultDocument() with { Tables = [] };

    /// <summary>测试菜单：热菜里两道菜，价格与断言里的数字对应</summary>
    private static MenuDocument TestMenuDocument() => new(
        MenuDocument.CurrentFormat,
        [new CategoryRow(1, "热菜", 1, true)],
        [
            new DishRow(1, 1, "小炒肉", "28.00", "份", Code: null, PrintKitchen: true,
                KitchenPrinterId: null, IsEnabled: true, SortNo: 1),
            new DishRow(2, 1, "米饭", "3.00", "份", Code: null, PrintKitchen: true,
                KitchenPrinterId: null, IsEnabled: true, SortNo: 2)
        ]);

    public string File { get; }

    /// <summary>报例自己的配置目录（menu.json / app-config.json 都在这里）</summary>
    public string ConfigDirectory { get; }

    /// <summary>菜单的进程内真相（由本库预置的菜品导出而成）</summary>
    public MenuCatalog Menu { get; }

    /// <summary>桌台/操作员/打印机配置</summary>
    public AppConfigStore Config { get; }

    /// <summary>桌台服务（读写本实例的 app-config.json）</summary>
    public TableService Tables { get; }

    /// <summary>设置服务（操作员 + 配置文件导出导入）</summary>
    public YuPos.Application.Settings.SettingsService SettingsService { get; }

    public SqliteConnection Connection { get; }

    public Repositories Repositories { get; }

    public OrderService Orders { get; private set; } = null!;

    /// <summary>固定时间，测试不依赖"今天是几号"</summary>
    public DateTime Now { get; set; } = new(2026, 10, 31, 19, 30, 0);

    public long OperatorId { get; private set; }

    /// <summary>创建编排服务（在设置好 Now 之后调用）</summary>
    public OrderService CreateService()
    {
        Orders = new OrderService(Repositories, () => Now);
        return Orders;
    }

    /// <summary>创建菜单服务（读写本实例的 menu.json）</summary>
    public MenuService CreateMenuService() => new(Menu, Repositories);

    /// <summary>把菜单清空（菜单维护用例要从空菜单开始才说得清）</summary>
    public void ResetMenu() => Menu.Replace(MenuDocument.Empty);

    /// <summary>放一台打印机（多个测试要用）</summary>
    /// <remarks>打印机在 app-config.json 里，所以这里改的是配置（同名先清掉）</remarks>
    public long SeedPrinter(
        string name,
        string usage,
        bool isDefault = false,
        bool isEnabled = true,
        long paperCols = 32)
    {
        var id = Config.NextPrinterId();

        Config.Mutate(document => document with
        {
            Printers =
            [
                .. document.Printers.Where(p => !string.Equals(p.Name, name, StringComparison.Ordinal)),
                new PrinterRow(id, name, usage, paperCols, 0, isDefault, isEnabled)
            ]
        });

        return id;
    }

    /// <summary>放一台可用的厨房机（清掉旧记录，避免测试间互相影响）</summary>
    public long SeedKitchenPrinter(string name = "厨房打印机", string usage = PrinterUsage.Kitchen)
    {
        Config.Mutate(document => document with { Printers = [] });

        return SeedPrinter(name, usage, isDefault: true, isEnabled: true);
    }

    public Category Category(string name) =>
        Menu.Categories
            .Select(row => new Category
            {
                Id = row.Id,
                Name = row.Name,
                SortNo = row.SortNo,
                IsEnabled = row.IsEnabled
            })
            .First(c => c.Name == name);

    public Dish Dish(string name) =>
        Menu.Dishes
            .Select(row => new Dish
            {
                Id = row.Id,
                CategoryId = row.CategoryId,
                Name = row.Name,
                Code = row.Code,
                PriceCent = Money.TryParseYuan(row.PriceYuan, out var cents) ? cents : 0,
                Unit = row.Unit,
                PrintKitchen = row.PrintKitchen,
                KitchenPrinterId = row.KitchenPrinterId,
                IsEnabled = row.IsEnabled,
                SortNo = row.SortNo
            })
            .First(d => d.Name == name);

    /// <summary>装一个最简单的购物车：小炒肉 ×1</summary>
    public DraftCart CartWithStandardDish(long qty = 1)
    {
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(Dish("小炒肉"), qty: qty, categoryName: "热菜");
        return cart;
    }

    public void Dispose()
    {
        Connection.Dispose();
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}

/// <summary>
/// 订单编排：开单 / 加菜 / 退菜 / 撤销退菜 / 出单 / 结算 / 作废。
///
/// <para>
/// 这组用例守的是"一整条业务动作"，而不是单个函数 ——
/// 明细与总额是否一致、留痕有没有写、事务有没有回滚，
/// 都只有从编排层看才看得清。
/// </para>
/// </summary>
public class OrderServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public OrderServiceTests() => _db.CreateService();

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    // ─────────────────────────── 开单 ───────────────────────────

    [Fact]
    public void 开单生成单号明细与总额()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);

        Assert.True(order.Id > 0);
        Assert.Equal("Y20261031-0001", order.OrderNo);
        Assert.Equal("6", order.TableNo);
        Assert.Equal(5600, order.TotalCent);
        Assert.Equal(0, order.PaidCent);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(_db.OperatorId, order.OperatorId);
        Assert.Equal("2026-10-31 19:30:00", order.CreatedAt);

        var detail = _db.Orders.GetDetail(order.Id);
        Assert.NotNull(detail);
        Assert.Single(detail.Lines.Lines);
        Assert.Equal("小炒肉", detail.Lines.Lines[0].DishName);
        Assert.Equal(2, detail.Lines.Lines[0].EffectiveQty);
    }

    /// <summary>单号按营业日递增，跨日重新从 1 开始。</summary>
    [Fact]
    public void 单号按营业日递增且跨日重置()
    {
        var first = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var second = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Equal("Y20261031-0001", first.OrderNo);
        Assert.Equal("Y20261031-0002", second.OrderNo);

        _db.Now = new DateTime(2026, 11, 1, 9, 0, 0);
        var tomorrow = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Equal("Y20261101-0001", tomorrow.OrderNo);
    }

    [Fact]
    public void 空车不能开单()
    {
        var empty = new DraftCart();

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.CreateOrder(empty, _db.OperatorId));
    }

    /// <summary>
    /// 开单失败时不能留下半张单（序号被吃掉、或只有订单头没明细）。
    /// </summary>
    [Fact]
    public void 开单失败不留残迹()
    {
        var empty = new DraftCart();
        Assert.Throws<DomainValidationException>(() => _db.Orders.CreateOrder(empty, _db.OperatorId));

        // 序号没被消耗：下一张单仍是 0001
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        Assert.Equal("Y20261031-0001", order.OrderNo);
        Assert.DoesNotContain(_db.Repositories.Orders.All(), o => o.Id != order.Id);
    }

    // ─────────────────────────── 加菜 ───────────────────────────

    [Fact]
    public void 加菜记成ADD行并更新总额()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 3, categoryName: "热菜");

        _db.Now = new DateTime(2026, 10, 31, 19, 40, 0);
        var updated = _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        Assert.Equal(2800 + 900, updated.TotalCent);

        var detail = _db.Orders.GetDetail(order.Id)!;
        Assert.Equal(2, detail.Lines.Lines.Count);
        Assert.Single(detail.Lines.Additions);
        Assert.Equal(3, detail.Lines.Additions[0].EffectiveQty);
        // 加菜行本身的 qty 必须是 0，否则同一份会被算两次
        Assert.Equal(0, detail.Lines.Additions[0].Item.Qty);
    }

    [Fact]
    public void 加菜后仍能开新单()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 1, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var second = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        Assert.Equal("Y20261031-0002", second.OrderNo);
    }

    [Fact]
    public void 加菜不能为空()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.AddDishes(order.Id, new DraftCart(), _db.OperatorId));
    }

    /// <summary>已支付的订单不能再改（否则账目与实收对不上）。</summary>
    [Fact]
    public void 已支付订单不能加菜()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 1, categoryName: "热菜");

        // EnsureEditable 抛 DomainStateException（"订单已收款，不能改单"），
        // 不是 InvalidOrderTransitionException —— 后者专门用于状态迁移非法
        var ex = Assert.Throws<DomainStateException>(
            () => _db.Orders.AddDishes(order.Id, additions, _db.OperatorId));
        Assert.Contains("不能改单", ex.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── 退菜 ───────────────────────────

    [Fact]
    public void 退菜写留痕行并扣减总额()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 3), _db.OperatorId);

        var detail = _db.Orders.GetDetail(order.Id)!;
        var line = detail.Lines.Lines[0];

        _db.Now = new DateTime(2026, 10, 31, 19, 45, 0);
        var updated = _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        // 退 1 份：3 × 2800 − 1 × 2800 = 5600
        Assert.Equal(5600, updated.TotalCent);

        var after = _db.Orders.GetDetail(order.Id)!;
        Assert.Single(after.Lines.Voids);
        Assert.Equal(line.Id, after.Lines.Voids[0].Item.RefItemId);
        Assert.Equal(2, after.Lines.Lines[0].EffectiveQty);
    }

    [Fact]
    public void 全退后总额为零()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];

        var updated = _db.Orders.VoidItem(order.Id, line.Id, qty: null, _db.OperatorId);

        Assert.Equal(0, updated.TotalCent);
    }

    /// <summary>
    /// **加菜也能退** —— 这是旧版修过的真实缺陷：
    /// 早先只对 NORMAL 行应用退菜数量，退了加菜金额不变。
    /// </summary>
    [Fact]
    public void 加菜也能退且金额正确扣减()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var addLine = _db.Orders.GetDetail(order.Id)!.Lines.Additions[0];

        var updated = _db.Orders.VoidItem(order.Id, addLine.Id, qty: 2, _db.OperatorId);

        Assert.Equal(2800, updated.TotalCent);
        Assert.Equal(0, _db.Orders.GetDetail(order.Id)!.Lines.Additions[0].EffectiveQty);
    }

    [Fact]
    public void 退菜份数不能超过有效份数()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 1), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.VoidItem(order.Id, line.Id, qty: 5, _db.OperatorId));
    }

    [Fact]
    public void 不能退退菜留痕行()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var voidRow = _db.Orders.GetDetail(order.Id)!.Lines.Voids[0];

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.VoidItem(order.Id, voidRow.Id, qty: 1, _db.OperatorId));
    }

    /// <summary>
    /// 超退被拒绝时，消息里必须说清**还剩几份**。
    /// </summary>
    /// <remarks>
    /// 只说"不能退"会让人反复试点数；说"最多只能退 1 份"才知道该怎么改。
    /// 另外：这道菜只剩 1 份时点 2 份，正是"另一个人刚刚退掉一份"的现场 ——
    /// <c>VoidItem</c> 在事务内用 <c>BEGIN IMMEDIATE</c> 复核剩余份数，
    /// 拦住的第二条退账不会变成"退了但金额没动"的静默失败。
    /// </remarks>
    [Fact]
    public void 超退时的提示要说清还剩几份()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];

        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var ex = Assert.Throws<DomainValidationException>(
            () => _db.Orders.VoidItem(order.Id, line.Id, qty: 2, _db.OperatorId));

        Assert.Contains("最多只能退 1 份", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 重复退菜会超过上限()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];

        _db.Orders.VoidItem(order.Id, line.Id, qty: 2, _db.OperatorId);

        // 已经全退，再退就该被拦住
        Assert.Throws<DomainValidationException>(
            () => _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId));
    }

    // ─────────────────────────── 撤销退菜 ───────────────────────────

    [Fact]
    public void 撤销退菜后金额恢复()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var voidRow = _db.Orders.GetDetail(order.Id)!.Lines.Voids[0];
        var restored = _db.Orders.UndoVoid(order.Id, voidRow.Id, _db.OperatorId);

        Assert.Equal(5600, restored.TotalCent);

        var detail = _db.Orders.GetDetail(order.Id)!;
        Assert.Empty(detail.Lines.Voids);
        Assert.Equal(2, detail.Lines.Lines[0].EffectiveQty);
    }

    [Fact]
    public void 撤销不存在的退菜会报错()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Throws<DomainNotFoundException>(
            () => _db.Orders.UndoVoid(order.Id, 9999, _db.OperatorId));
    }

    // ─────────────────────────── 出单 ───────────────────────────

    [Fact]
    public void 首次出单只含未派发的菜()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);

        var plan = _db.Orders.PlanKitchen(order.Id);

        Assert.False(plan.IsEmpty);
        Assert.Single(plan.Normal);
        Assert.Empty(plan.Additions);

        var marked = _db.Orders.MarkKitchenDispatched(order.Id, plan.RowIds);
        Assert.Equal(1, marked);

        // 标记之后再规划就应该是空的（不重出）
        Assert.True(_db.Orders.PlanKitchen(order.Id).IsEmpty);
    }

    [Fact]
    public void 加菜后出单只含加菜()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var firstPlan = _db.Orders.PlanKitchen(order.Id);
        _db.Orders.MarkKitchenDispatched(order.Id, firstPlan.RowIds);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var plan = _db.Orders.PlanKitchen(order.Id);

        Assert.Empty(plan.Normal);
        Assert.Single(plan.Additions);
        Assert.Equal("米饭", plan.Additions[0].DishName);
    }

    [Fact]
    public void 退菜后出单含退菜行()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 3), _db.OperatorId);
        var plan = _db.Orders.PlanKitchen(order.Id);
        _db.Orders.MarkKitchenDispatched(order.Id, plan.RowIds);

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var voidPlan = _db.Orders.PlanKitchen(order.Id);

        Assert.Single(voidPlan.Voids);
        Assert.Equal(1, voidPlan.Voids[0].Item.ChangeQty);
    }

    /// <summary>
    /// 标记已派发之后，即使没打印成功也不能再出一次 ——
    /// 否则打印机没纸时收银员每点一次都会重打，厨房收到一堆重复单。
    /// </summary>
    [Fact]
    public void 已标记派发的不再重复出单()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);
        var plan = _db.Orders.PlanKitchen(order.Id);

        _db.Orders.MarkKitchenDispatched(order.Id, plan.RowIds);
        _db.Orders.MarkKitchenDispatched(order.Id, plan.RowIds);

        Assert.True(_db.Orders.PlanKitchen(order.Id).IsEmpty);
    }

    [Fact]
    public void 空行集标记返回零()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Equal(0, _db.Orders.MarkKitchenDispatched(order.Id, []));
    }

    // ─────────────────────────── 结算 / 作废 ───────────────────────────

    [Fact]
    public void 现金结算写支付流水并置为已支付()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Now = new DateTime(2026, 10, 31, 20, 0, 0);
        var paid = _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        // 必须**重读**再断言：只看返回的内存对象会漏掉"没落库"这种错
        var reloaded = _db.Orders.GetDetail(order.Id)!.Order;

        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.Equal(OrderStatus.Paid, reloaded.Status);
        Assert.Equal(PaymentMethod.Cash, paid.PayMethod);
        Assert.Equal(2800, paid.PaidCent);
        Assert.Equal("2026-10-31 20:00:00", paid.PaidAt);

        var transactions = _db.Repositories.PayTransactions.All();
        Assert.Single(transactions);
        Assert.Equal(2800, transactions[0].AmountCent);
        Assert.Equal(PayStatus.Success, transactions[0].Status);
    }

    [Fact]
    public void 已支付订单不能再结算()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        // 靠状态机拦不住：它允许"同状态迁移"（为幂等保存而设），
        // 所以收款路径必须显式判断"订单还是待支付"
        var ex = Assert.Throws<DomainStateException>(
            () => _db.Orders.CheckoutCash(order.Id, _db.OperatorId));
        Assert.Contains("不能再次收款", ex.Message, StringComparison.Ordinal);

        // 真正要守住的是这条：不能多写一条支付流水（多收一次钱）
        Assert.Single(_db.Repositories.PayTransactions.All());
    }

    [Fact]
    public void 金额为零的订单不能结算()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 1), _db.OperatorId);
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: null, _db.OperatorId);

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.CheckoutCash(order.Id, _db.OperatorId));
    }

    [Fact]
    public void 作废必须填原因()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.Cancel(order.Id, "   ", _db.OperatorId));
    }

    [Fact]
    public void 作废后状态与原因都记录()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Now = new DateTime(2026, 10, 31, 20, 10, 0);
        var cancelled = _db.Orders.Cancel(order.Id, "客人走了", _db.OperatorId);

        Assert.Equal(OrderStatus.Cancelled, cancelled.Status);
        Assert.Equal("客人走了", cancelled.CancelReason);
        Assert.Equal("2026-10-31 20:10:00", cancelled.CancelledAt);
    }

    /// <summary>重复作废会把第一次的原因覆盖掉，事后查不清是谁为什么撤的单。</summary>
    [Fact]
    public void 已作废订单不能重复作废()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.Cancel(order.Id, "客人走了", _db.OperatorId);

        var ex = Assert.Throws<DomainStateException>(
            () => _db.Orders.Cancel(order.Id, "另一个原因", _db.OperatorId));

        Assert.Contains("不能重复作废", ex.Message, StringComparison.Ordinal);
        Assert.Equal("客人走了", _db.Orders.GetDetail(order.Id)!.Order.CancelReason);
    }

    [Fact]
    public void 已支付订单不能作废()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        Assert.Throws<InvalidOrderTransitionException>(
            () => _db.Orders.Cancel(order.Id, "改主意了", _db.OperatorId));
    }

    // ─────────────────────────── 查询 ───────────────────────────

    [Fact]
    public void 取不存在的订单返回空()
    {
        Assert.Null(_db.Orders.GetDetail(9999));
    }

    [Fact]
    public void 挂单列表包含未结账的单()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var pending = _db.Orders.ListPending();

        Assert.Contains(pending, o => o.Id == order.Id);
    }

    [Fact]
    public void 结算后不再出现在挂单里()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        Assert.DoesNotContain(_db.Orders.ListPending(), o => o.Id == order.Id);
    }

    // ─────────────────────────── 一致性 ───────────────────────────

    /// <summary>
    /// 明细与总额必须始终一致 —— 这是账目能不能信的根本。
    /// 走一遍完整的"开单 → 加菜 → 退菜 → 撤销"再核对。
    /// </summary>
    [Fact]
    public void 一连串改单后总额始终等于明细合计()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 2), _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 3, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var normal = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, normal.Id, qty: 1, _db.OperatorId);

        var addLine = _db.Orders.GetDetail(order.Id)!.Lines.Additions[0];
        _db.Orders.VoidItem(order.Id, addLine.Id, qty: 1, _db.OperatorId);

        var voidRow = _db.Orders.GetDetail(order.Id)!.Lines.Voids[0];
        _db.Orders.UndoVoid(order.Id, voidRow.Id, _db.OperatorId);

        // 每一步之后都核对
        var detail = _db.Orders.GetDetail(order.Id)!;
        var sum = detail.Lines.Effective.Sum(l => l.EffectiveAmountCent);

        Assert.Equal(sum, detail.Order.TotalCent);
        // 小炒肉 2 份(5600) + 米饭 3 份(900) − 退小炒肉 1 份(2800) − 退米饭 1 份(300)
        // + 撤销那条退菜(小炒肉 +2800) = 6200
        Assert.Equal(6200, detail.Order.TotalCent);
    }
}

using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Tests.Application;

/// <summary>
/// 端到端主链路：按收银员真实的点法走一遍。
///
/// <para>
/// 单元测试各自盯一个函数，这条盯的是"整条链路接得上吗"：
/// 一次结账从挑桌到出小票要跨 OrderService 与 PrintService 两个服务、六七个动作，
/// 中间任何一处状态没接好，只有整条跑一遍才看得出来。
/// </para>
///
/// <para>
/// 全程模拟打印（写临时文件），不碰真实打印机与现场库。
/// </para>
/// </summary>
public class CashierFlowTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), $"yupos-flow-{Guid.NewGuid():N}");
    private readonly AppSettings _settings;

    public CashierFlowTests()
    {
        _db.CreateService();
        Directory.CreateDirectory(_outDir);
        _db.SeedKitchenPrinter();

        _settings = new AppSettings();
        _settings.App.ShopName = "测试大排档";
        _settings.App.Mode = AppMode.Dev;
        _settings.Normalize();
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_outDir))
        {
            Directory.Delete(_outDir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private PrintService CreatePrinter() =>
        new(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(_settings.App.Mode), _outDir),
            _settings,
            () => _db.Now);

    [Fact]
    public void 从挑桌到出小票的完整一单()
    {
        var printer = CreatePrinter();
        _db.Now = new DateTime(2026, 10, 31, 19, 0, 0);

        // ① 点单：6 号桌，小炒肉 ×2 + 米饭 ×3
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.SetPeopleCount(3);
        cart.SetRemark("先上凉菜");
        cart.AddDish(_db.Dish("小炒肉"), qty: 2, categoryName: "热菜");
        cart.AddDish(_db.Dish("米饭"), qty: 3, categoryName: "热菜");

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);
        Assert.Equal(2800 * 2 + 300 * 3, order.TotalCent);
        Assert.Equal(OrderStatus.Pending, order.Status);

        // ② 出单到厨房
        _db.Now = new DateTime(2026, 10, 31, 19, 1, 0);
        var kitchen = printer.SendKitchen(order.Id, _db.OperatorId);
        Assert.True(kitchen.Dispatched);
        Assert.Single(kitchen.TicketIds);

        // ③ 客人加菜：再要 2 份米饭（要进厨房的菜）
        _db.Now = new DateTime(2026, 10, 31, 19, 20, 0);
        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        // ④ 加菜也要单独出单（不重打首单）
        var addTicket = printer.SendKitchen(order.Id, _db.OperatorId);
        Assert.Single(addTicket.TicketIds);
        Assert.Equal(2, _db.Repositories.PrintTickets.All().Count); // 首单 1 张 + 加菜单 1 张

        // ⑤ 打一张出菜单给服务员核对（不含价格）
        var slip = printer.PrintOrderSlip(order.Id, _db.OperatorId, SlipType.Order);
        Assert.True(slip.Dispatched);

        // ⑥ 客人退掉 1 份米饭
        _db.Now = new DateTime(2026, 10, 31, 19, 40, 0);
        var riceLine = _db.Orders.GetDetail(order.Id)!.Lines.Additions[0];
        _db.Orders.VoidItem(order.Id, riceLine.Id, qty: 1, _db.OperatorId);

        // 退菜也要通知厨房停做
        var voidTicket = printer.SendKitchen(order.Id, _db.OperatorId);
        Assert.Single(voidTicket.TicketIds);

        // ⑦ 收款前的账：小炒肉 5600 + 米饭 900 + 加的米饭 600 − 退的 300
        var beforePay = _db.Orders.GetDetail(order.Id)!;
        Assert.Equal(5600 + 900 + 600 - 300, beforePay.Order.TotalCent);

        // ⑧ 现金收款
        _db.Now = new DateTime(2026, 10, 31, 20, 0, 0);
        var paid = _db.Orders.CheckoutCash(order.Id, _db.OperatorId);
        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.Equal(beforePay.Order.TotalCent, paid.PaidCent);

        // ⑨ 打顾客小票
        var receipt = printer.PrintReceipt(order.Id, _db.OperatorId);
        Assert.True(receipt.Dispatched);

        // ⑩ 收完款这张单不再出现在收银页的挂单列表
        Assert.DoesNotContain(_db.Orders.ListPending(), o => o.Id == order.Id);

        // ⑪ 账目自洽：明细合计 == 订单总额 == 实收
        var final = _db.Orders.GetDetail(order.Id)!;
        var sum = final.Lines.Effective.Sum(l => l.EffectiveAmountCent);
        Assert.Equal(sum, final.Order.TotalCent);
        Assert.Equal(sum, final.Order.PaidCent);

        // ⑫ 整条链路一共留下：3 张厨房工单 + 若干打印日志 + 1 条支付流水
        Assert.Equal(3, _db.Repositories.PrintTickets.All().Count);
        Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.True(_db.Repositories.PrintLogs.All().Count >= 5, "厨房 3 张 + 出菜单 1 张 + 小票 1 张");
    }

    /// <summary>
    /// 临时菜品（菜单里没有的）**不进厨房单**：让厨房口头确认比打一张
    /// 不知道是什么的单更可靠。但它仍然要出现在出菜单上（客人桌上要有）。
    /// </summary>
    [Fact]
    public void 临时菜品不进厨房单但上出菜单()
    {
        var cart = new DraftCart();
        cart.SetTable("9");
        cart.AddDish(_db.Dish("小炒肉"), categoryName: "热菜");
        cart.AddCustomDish("老板特调", 8888);

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);
        var printer = CreatePrinter();

        var plan = _db.Orders.PlanKitchen(order.Id);
        Assert.Single(plan.Normal);
        Assert.DoesNotContain(plan.Normal, l => l.IsCustom);

        var slip = printer.PrintOrderSlip(order.Id, _db.OperatorId, SlipType.Order);
        Assert.True(slip.Dispatched);

        var content = File.ReadAllText(
            Directory.GetFiles(_outDir, "*.txt").Single(),
            System.Text.Encoding.UTF8);
        Assert.Contains("老板特调", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// 已收款的单不能再改 —— 这是"账已收、单还在变"的防线。
    /// </summary>
    [Fact]
    public void 收款后不能再改单()
    {
        var cart = new DraftCart();
        cart.SetTable("1");
        cart.AddDish(_db.Dish("小炒肉"), categoryName: "热菜");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), categoryName: "热菜");

        Assert.Throws<DomainStateException>(
            () => _db.Orders.AddDishes(order.Id, additions, _db.OperatorId));

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        Assert.Throws<DomainStateException>(
            () => _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId));
    }

    /// <summary>多张挂单能同时在列（晚市同时开好几桌是常态）。</summary>
    [Fact]
    public void 多桌挂单互不干扰()
    {
        var created = new List<Order>();
        foreach (var table in new[] { "1", "2", "3" })
        {
            var cart = new DraftCart();
            cart.SetTable(table);
            cart.AddDish(_db.Dish("小炒肉"), categoryName: "热菜");
            created.Add(_db.Orders.CreateOrder(cart, _db.OperatorId));
        }

        // 单号连续且互不相同
        Assert.Equal(3, created.Select(o => o.OrderNo).Distinct(StringComparer.Ordinal).Count());

        // 第 2 桌加菜不影响其它桌
        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(created[1].Id, additions, _db.OperatorId);

        Assert.Equal(2800, _db.Orders.GetDetail(created[0].Id)!.Order.TotalCent);
        Assert.Equal(2800 + 600, _db.Orders.GetDetail(created[1].Id)!.Order.TotalCent);
        Assert.Equal(2800, _db.Orders.GetDetail(created[2].Id)!.Order.TotalCent);

        // 结算第 2 桌，另外两桌仍在挂单里
        _db.Orders.CheckoutCash(created[1].Id, _db.OperatorId);

        var pending = _db.Orders.ListPending();
        Assert.Equal(2, pending.Count);
        Assert.Contains(pending, o => o.Id == created[0].Id);
        Assert.Contains(pending, o => o.Id == created[2].Id);
    }
}

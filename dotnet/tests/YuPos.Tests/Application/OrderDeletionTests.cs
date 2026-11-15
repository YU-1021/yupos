using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 清空 / 删除订单（开发与测试用）。
///
/// <para>
/// <b>为什么这组测试不能省</b>：删除涉及 5 张表与一个自引用外键
/// （<c>order_item.ref_item_id</c> 指向被退的那一行），顺序错了就会撞外键；
/// 而"清空订单"本身是调试工具，出问题时最需要它可用 ——
/// 它要是删不干净或者删坏了别的数据，调试反而更麻烦。
/// </para>
///
/// <para>
/// 另一半同样重要：<b>它只能删订单，不能动菜单、桌台、操作员</b>。
/// 否则"清空订单"就变成了"重建数据库"，反复测试要重新录菜单。
/// </para>
/// </summary>
public class OrderDeletionTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public OrderDeletionTests()
    {
        _db.CreateService();
        _db.SeedKitchenPrinter();
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    // ─────────────────────────── 删一张 ───────────────────────────

    [Fact]
    public void 删一张单会连带删掉明细与支付流水()
    {
        var cart = _db.CartWithStandardDish(qty: 2);
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        Assert.Single(_db.Repositories.PayTransactions.All());

        Assert.True(_db.Orders.DeleteOrder(order.Id));

        Assert.Null(_db.Orders.GetDetail(order.Id));
        Assert.Empty(_db.Repositories.OrderItems.All());
        Assert.Empty(_db.Repositories.PayTransactions.All());
    }

    [Fact]
    public void 只删指定的那一张()
    {
        var first = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var second = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Orders.DeleteOrder(first.Id);

        Assert.Null(_db.Orders.GetDetail(first.Id));
        Assert.NotNull(_db.Orders.GetDetail(second.Id));
    }

    [Fact]
    public void 删不存在的单返回false()
    {
        Assert.False(_db.Orders.DeleteOrder(9999));
    }

    // ─────────────────────────── 有退菜留痕的单 ───────────────────────────

    /// <summary>
    /// **最容易出错的一种**：退菜行指向被退的行（自引用外键）。
    /// 不先断开引用就直接删会撞外键。
    /// </summary>
    [Fact]
    public void 含有退菜留痕的单也能删干净()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(qty: 3), _db.OperatorId);

        // 退 1 份、再撤销、再退 2 份 —— 造出多条退菜留痕与自引用
        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var voidRow = _db.Orders.GetDetail(order.Id)!.Lines.Voids[0];
        _db.Orders.UndoVoid(order.Id, voidRow.Id, _db.OperatorId);
        _db.Orders.VoidItem(order.Id, line.Id, qty: 2, _db.OperatorId);

        // 加菜也要有（ADD 行）
        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var detail = _db.Orders.GetDetail(order.Id)!;
        Assert.True(detail.Lines.Voids.Count > 0, "用例前提：应当有退菜留痕");

        Assert.True(_db.Orders.DeleteOrder(order.Id));

        Assert.Empty(_db.Repositories.OrderItems.All());
        Assert.Null(_db.Orders.GetDetail(order.Id));
    }

    // ─────────────────────────── 有打印记录的单 ───────────────────────────

    [Fact]
    public void 有厨房工单与打印日志的单也能删()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var printer = new YuPos.Application.Printing.PrintService(
            _db.Repositories,
            _db.Orders,
            new YuPos.Hardware.Printing.PrintDispatcher(
                () => YuPos.Domain.Runtime.AppMode.Derive(YuPos.Domain.Runtime.AppMode.Dev)),
            new YuPos.Domain.Runtime.AppSettings().Normalize(),
            _db.Menu,
            _db.Config,
            () => _db.Now);

        printer.SendKitchen(order.Id, _db.OperatorId);

        Assert.NotEmpty(_db.Repositories.PrintTickets.All());
        Assert.NotEmpty(_db.Repositories.PrintLogs.All());

        Assert.True(_db.Orders.DeleteOrder(order.Id));

        // 打印工单已改为内存队列（不落库），删订单不再连带清它 ——
        // 补打时取不到订单会回退显示 #订单id，不会出错
        Assert.NotNull(_db.Repositories.PrintTickets);
        Assert.Empty(_db.Repositories.PrintLogs.All());
        Assert.Empty(_db.Repositories.OrderItems.All());
    }

    // ─────────────────────────── 清空全部 ───────────────────────────

    /// <summary>
    /// **清空只删未结账/已作废的单**：已收款的账目（订单 + 流水）必须留着。
    /// </summary>
    /// <remarks>
    /// 默认值原来是"全删 + 单号归零"，而入口只是自检面板上一个按钮 ——
    /// 点错一次就把营业额与 <c>pay_log</c>（对账唯一证据）一起删掉，
    /// 还把单号归零（单号同时是微信 <c>out_trade_no</c>）。
    /// </remarks>
    [Fact]
    public void 清空订单只删未结账单_已收款的留着()
    {
        // 造三张单：一张已结账、一张挂单、一张作废
        var paid = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(paid.Id, _db.OperatorId);

        _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var cancelled = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.Cancel(cancelled.Id, "测试作废", _db.OperatorId);

        var tablesBefore = _db.Config.Tables.Count;
        var dishesBefore = _db.Menu.Dishes.Count;
        var categoriesBefore = _db.Menu.Categories.Count;
        var operatorsBefore = _db.Config.Operators.Count;
        var paidTxBefore = _db.Repositories.PayTransactions.ListByOrder(paid.Id).Count;

        var result = _db.Orders.DeleteAllOrders();

        // 删掉的是挂单 + 作废那两张；已结账那张留着
        Assert.Equal(2, result.Deleted);
        Assert.Equal(1, result.Kept);

        var survivor = Assert.Single(_db.Repositories.Orders.All());
        Assert.Equal(paid.Id, survivor.Id);

        // 它的支付流水与明细也都在（账目完整）
        Assert.Equal(paidTxBefore, _db.Repositories.PayTransactions.ListByOrder(paid.Id).Count);
        Assert.NotEmpty(_db.Repositories.OrderItems.ListByOrder(paid.Id));

        // 关键：菜单（menu.json）、桌台（app-config.json）、操作员一个都不能少
        Assert.Equal(tablesBefore, _db.Config.Tables.Count);
        Assert.Equal(dishesBefore, _db.Menu.Dishes.Count);
        Assert.Equal(categoriesBefore, _db.Menu.Categories.Count);
        Assert.Equal(operatorsBefore, _db.Config.Operators.Count);
    }

    /// <summary>显式要求全删时（开发/测试）才连已收款的一起删，并可归零单号。</summary>
    [Fact]
    public void 显式要求全删时连已收款的一起删()
    {
        var paid = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(paid.Id, _db.OperatorId);

        var result = _db.Orders.DeleteAllOrders(includeSettled: true, resetNumbering: true);

        Assert.Equal(1, result.Deleted);
        Assert.Equal(0, result.Kept);
        Assert.Empty(_db.Repositories.Orders.All());

        var fresh = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        Assert.EndsWith("-0001", fresh.OrderNo, StringComparison.Ordinal);
    }

    [Fact]
    public void 清空后订单还能正常开且单号不再从0001重来()
    {
        _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var second = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        Assert.EndsWith("-0002", second.OrderNo, StringComparison.Ordinal);

        _db.Orders.DeleteAllOrders();

        // 单号**不归零**（默认）：避免与已经打给客人、报给微信的历史单号重复
        var fresh = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.EndsWith("-0003", fresh.OrderNo, StringComparison.Ordinal);
        Assert.Single(_db.Repositories.Orders.All());
    }

    [Fact]
    public void 空库清空返回零且不报错()
    {
        Assert.Equal(0, _db.Orders.DeleteAllOrders().Deleted);
        Assert.Equal(0, _db.Orders.DeleteAllOrders().Deleted);
    }

    /// <summary>清空后桌台必须恢复"空闲"（占用状态由挂单推导，单没了自然空闲）。</summary>
    [Fact]
    public void 清空后桌台恢复空闲()
    {
        // 桌台图只显示"已登记的桌台"，所以要先登记一张（桌台在 app-config.json）
        _db.Tables.Add("6", "大厅");

        var cart = _db.CartWithStandardDish();
        cart.SetTable("6");
        _db.Orders.CreateOrder(cart, _db.OperatorId);

        var tables = _db.Tables;
        Assert.Contains(tables.Map().SelectMany(g => g.Slots), s => s.IsOccupied);

        _db.Orders.DeleteAllOrders();

        Assert.DoesNotContain(tables.Map().SelectMany(g => g.Slots), s => s.IsOccupied);
    }
}

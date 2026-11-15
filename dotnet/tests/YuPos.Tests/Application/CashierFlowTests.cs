using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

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
            _db.Menu,
            _db.Config,
            () => _db.Now);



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
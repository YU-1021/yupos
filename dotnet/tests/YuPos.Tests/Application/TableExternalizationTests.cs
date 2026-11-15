using YuPos.Domain;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 桌台外置之后的行为：桌台在 <c>app-config.json</c>，订单里仍存<b>桌名快照</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么这条线值得单独守</b>：</para>
/// <list type="number">
///   <item>桌台搬出库之后，<b>改桌名不能改历史单据</b> —— 昨天那张单还是"6"，
///     不能因为今天把桌改叫"靠窗6"就跟着变。</item>
///   <item><b>文件里加的桌要能开台</b>：桌台图只显示已登记的桌，
///     没登记的桌连单都开不了。</item>
/// </list>
/// </remarks>
public class TableExternalizationTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public TableExternalizationTests() => _db.CreateService();

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 文件里加的桌能开台下单()
    {
        var table = _db.Tables.Add("外摆1", "外摆");

        var cart = new DraftCart();
        cart.SetTable(table.Name);
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        Assert.Equal("外摆1", order.TableNo);
        Assert.Contains(_db.Tables.Map().SelectMany(g => g.Slots), s => s.Table.Name == "外摆1");
    }

    [Fact]
    public void 桌台改名不影响历史单据的桌号()
    {
        var table = _db.Tables.Add("6", "大厅");

        var cart = new DraftCart();
        cart.SetTable(table.Name);
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        // 改名（文件里换掉那一行）
        _db.Config.Mutate(document => document with
        {
            Tables = [.. document.Tables.Select(t => t.Id == table.Id ? t with { Name = "靠窗6" } : t)]
        });

        Assert.Equal("6", _db.Repositories.Orders.GetByKey(order.Id)!.TableNo);
        Assert.Contains(_db.Config.Tables, t => t.Name == "靠窗6");
    }

    [Fact]
    public void 停用的桌从桌台图消失但还能在管理页看到()
    {
        var table = _db.Tables.Add("外摆1", "外摆");

        _db.Tables.SetEnabled(table.Id, false);

        Assert.DoesNotContain(_db.Tables.Map().SelectMany(g => g.Slots), s => s.Table.Id == table.Id);
        Assert.Contains(_db.Tables.InArea("外摆"), t => t.Id == table.Id);
    }

    [Fact]
    public void 有挂单的桌不能删()
    {
        var table = _db.Tables.Add("6", "大厅");

        var cart = new DraftCart();
        cart.SetTable(table.Name);
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        _db.Orders.CreateOrder(cart, _db.OperatorId);

        var ex = Assert.Throws<DomainStateException>(() => _db.Tables.Remove(table.Id));
        Assert.Contains("未结账", ex.Message, StringComparison.Ordinal);

        // 停用是可以的
        _db.Tables.SetEnabled(table.Id, false);
    }

    [Fact]
    public void 新增桌台按区域排号且重名拦住()
    {
        var first = _db.Tables.Add("外摆1", "外摆");
        var second = _db.Tables.Add("外摆2", "外摆");

        Assert.True(second.SortNo > first.SortNo);
        Assert.Throws<DomainValidationException>(() => _db.Tables.Add("外摆1", "外摆"));
    }
}

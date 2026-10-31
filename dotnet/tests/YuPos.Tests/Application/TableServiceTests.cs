using YuPos.Application.Tables;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 桌台服务：桌台图的数据来源与桌台管理的写入口。
///
/// <para>
/// 重点守两件事：
/// <b>①"有人/空闲"必须由未结账单推导</b>（存字段就会不一致）；
/// <b>②有挂单的桌不能删</b>（删了那桌的账就对不上了）。
/// </para>
/// </summary>
public class TableServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public TableServiceTests() => _db.CreateService();

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private TableService Tables => new(_db.Repositories);

    private long AddTable(string name, string area) => Tables.Add(name, area).Id;

    // ─────────────────────────── 新增 / 分组 ───────────────────────────

    [Fact]
    public void 新增桌台失败时给出可读原因()
    {
        AddTable("1", TableArea.Hall);

        Assert.Throws<DomainValidationException>(() => Tables.Add("1", TableArea.Hall));
        Assert.Throws<DomainValidationException>(() => Tables.Add("   ", TableArea.Hall));

        var ex = Assert.Throws<DomainValidationException>(() => Tables.Add("1", TableArea.Room));
        Assert.Contains("已经有叫", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>桌名跨区域也必须唯一：订单的桌号就是桌名，重名会指错桌。</summary>
    [Fact]
    public void 桌名跨区域也必须唯一()
    {
        AddTable("A1", TableArea.Hall);

        Assert.Throws<DomainValidationException>(() => Tables.Add("A1", TableArea.Room));
    }

    [Fact]
    public void 按区域分组且内置区域排在前面()
    {
        AddTable("1", TableArea.Hall);
        AddTable("包间1", TableArea.Room);
        AddTable("外摆1", "外摆");

        var map = Tables.Map();

        Assert.Equal(3, map.Count);
        Assert.Equal(TableArea.Hall, map[0].Area);
        Assert.Equal(TableArea.Room, map[1].Area);
        Assert.Equal("外摆", map[2].Area);
    }

    [Fact]
    public void 停用的桌台不出现在桌台图上()
    {
        var id = AddTable("9", TableArea.Hall);
        Tables.SetEnabled(id, false);

        Assert.DoesNotContain(Tables.Map().SelectMany(g => g.Slots), s => s.Table.Id == id);
        // 但管理页要能看到它（否则没法重新启用）
        Assert.Contains(Tables.InArea(TableArea.Hall), t => t.Id == id);
    }

    // ─────────────────────────── 占用状态 ───────────────────────────

    /// <summary>
    /// **占用状态必须由未结账单推导**，而不是单独存一个字段 ——
    /// 存字段迟早会出现"显示空闲但账还挂着"或"显示有人却没有单"。
    /// </summary>
    [Fact]
    public void 有未结账单即为有人结算后恢复空闲()
    {
        AddTable("6", TableArea.Hall);
        var slot = () => Tables.Map().SelectMany(g => g.Slots).Single(s => s.Table.Name == "6");

        Assert.False(slot().IsOccupied);

        // 开一张 6 号桌的单
        var cart = _db.CartWithStandardDish();
        cart.SetTable("6");
        cart.SetPeopleCount(4);
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        var busy = slot();
        Assert.True(busy.IsOccupied);
        Assert.Equal(order.Id, busy.PendingOrderId);
        Assert.Equal(4, busy.GuestCount);
        Assert.NotNull(busy.OpenedAt);

        // 结算后立刻恢复空闲
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);
        Assert.False(slot().IsOccupied);
    }

    [Fact]
    public void 打包单不占任何桌台()
    {
        AddTable("1", TableArea.Hall);

        var cart = _db.CartWithStandardDish();
        cart.SetTable(null);
        _db.Orders.CreateOrder(cart, _db.OperatorId);

        Assert.DoesNotContain(Tables.Map().SelectMany(g => g.Slots), s => s.IsOccupied);
    }

    [Fact]
    public void 能按桌名找到当前挂单()
    {
        AddTable("8", TableArea.Hall);

        var cart = _db.CartWithStandardDish();
        cart.SetTable("8");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        Assert.Equal(order.Id, Tables.PendingOrderOf("8")?.Id);
        Assert.Null(Tables.PendingOrderOf("9"));
    }

    // ─────────────────────────── 删除守卫 ───────────────────────────

    /// <summary>正在吃饭的桌被删掉，那桌的账就再也对不上了。</summary>
    [Fact]
    public void 有挂单的桌不能删除()
    {
        AddTable("6", TableArea.Hall);

        var cart = _db.CartWithStandardDish();
        cart.SetTable("6");
        _db.Orders.CreateOrder(cart, _db.OperatorId);

        var tableId = Tables.Map().SelectMany(g => g.Slots).Single(s => s.Table.Name == "6").Table.Id;

        var ex = Assert.Throws<DomainStateException>(() => Tables.Remove(tableId));
        Assert.Contains("未结账", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 结算后可以删除该桌()
    {
        AddTable("6", TableArea.Hall);

        var cart = _db.CartWithStandardDish();
        cart.SetTable("6");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var tableId = Tables.Map().SelectMany(g => g.Slots).Single(s => s.Table.Name == "6").Table.Id;

        Tables.Remove(tableId);

        Assert.DoesNotContain(Tables.Map().SelectMany(g => g.Slots), s => s.Table.Id == tableId);
        // 历史单据仍然保留那个桌名（订单按桌名关联，不因删桌而失真）
        Assert.Equal("6", _db.Orders.GetDetail(order.Id)!.Order.TableNo);
    }

    [Fact]
    public void 删除不存在的桌台会报错()
    {
        Assert.Throws<DomainNotFoundException>(() => Tables.Remove(9999));
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    [Fact]
    public void 新增桌名有默认建议值()
    {
        Assert.Equal("1", Tables.SuggestName(TableArea.Hall));

        AddTable("1", TableArea.Hall);
        Assert.Equal("2", Tables.SuggestName(TableArea.Hall));

        Assert.Equal("包间1", Tables.SuggestName(TableArea.Room));
    }

    [Fact]
    public void 区域列表包含自建区域()
    {
        AddTable("1", TableArea.Hall);
        AddTable("外摆1", "外摆");

        var areas = Tables.Areas();

        Assert.Contains(TableArea.Hall, areas);
        Assert.Contains("外摆", areas);
    }
}

using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 改单规则校验。对应旧版 <c>order.ipc.js</c> 里那些 <c>throw badRequest</c>，
/// 以及冒烟测试"退菜份数越界被拒绝"等断言。
/// </summary>
public class ItemChangeRulesTests
{
    private static OrderLineSet Set(params OrderItem[] items) =>
        OrderLineCalculator.Decorate(items);

    [Fact]
    public void 退菜份数留空表示全退()
    {
        var lineSet = Set(Item.Normal(1, "小炒肉", 2800, 3));
        var line = lineSet.Lines.Single();

        Assert.Equal(3, ItemChangeRules.ValidateVoid(new VoidRequest(line, null)));
    }

    [Fact]
    public void 退菜份数在有效数量以内被接受()
    {
        var lineSet = Set(Item.Normal(1, "小炒肉", 2800, 3));
        var line = lineSet.Lines.Single();

        Assert.Equal(2, ItemChangeRules.ValidateVoid(new VoidRequest(line, 2)));
    }

    [Fact]
    public void 退菜份数超过有效数量被拒绝并说明上限()
    {
        var lineSet = Set(Item.Normal(1, "小炒肉", 2800, 2));
        var line = lineSet.Lines.Single();

        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateVoid(new VoidRequest(line, 3)));

        Assert.Contains("最多只能退 2 份", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>退过一份之后再退，上限应以"剩下的有效数量"为准。</summary>
    [Fact]
    public void 部分退过之后上限按剩余份数()
    {
        var lineSet = Set(
            Item.Normal(1, "小炒肉", 2800, 3),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 2));
        var line = lineSet.Lines.Single(l => l.IsNormal);

        Assert.Equal(1, ItemChangeRules.ValidateVoid(new VoidRequest(line, null)));

        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateVoid(new VoidRequest(line, 2)));
        Assert.Contains("最多只能退 1 份", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 退菜留痕行不能再退()
    {
        var lineSet = Set(
            Item.Normal(1, "小炒肉", 2800, 2),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1));
        var voidRow = lineSet.Lines.Single(l => l.IsVoid);

        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateVoid(new VoidRequest(voidRow, 1)));

        Assert.Contains("退菜留痕", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 已全部退掉的菜不能再退()
    {
        var lineSet = Set(
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1));
        var line = lineSet.Lines.Single(l => l.IsNormal);

        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateVoid(new VoidRequest(line, 1)));

        Assert.Contains("已全部退掉", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void 退菜份数非正被拒绝(long qty)
    {
        var lineSet = Set(Item.Normal(1, "小炒肉", 2800, 3));
        var line = lineSet.Lines.Single();

        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateVoid(new VoidRequest(line, qty)));

        Assert.Contains("正整数", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 按id找明细_不存在时报该菜品不在本单中()
    {
        var lineSet = Set(Item.Normal(1, "小炒肉", 2800, 1));

        var ex = Assert.Throws<DomainNotFoundException>(
            () => ItemChangeRules.RequireLine(lineSet, 999));

        Assert.Contains("该菜品不在本单中", ex.Message, StringComparison.Ordinal);
        Assert.Equal("NOT_FOUND", ex.Code);
    }

    [Fact]
    public void 撤销退菜_目标必须是退菜留痕()
    {
        var lineSet = Set(
            Item.Normal(1, "小炒肉", 2800, 2),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1));

        // 退菜留痕可以撤销
        Assert.Equal(2, ItemChangeRules.RequireVoidRow(lineSet, 2).Id);

        // 普通行不能"撤销退菜"
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.RequireVoidRow(lineSet, 1));
        Assert.Contains("只能撤销退菜记录", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void 菜品数量非正被拒绝(long qty)
    {
        var ex = Assert.Throws<DomainValidationException>(() => ItemChangeRules.ValidateQty(qty));
        Assert.Contains("正整数", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 菜品数量合法时原样返回()
    {
        Assert.Equal(5, ItemChangeRules.ValidateQty(5));
    }

    [Fact]
    public void 临时菜品必须填名称()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateCustomItem("  ", 100, 1));

        Assert.Contains("临时菜品需要填写名称", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 临时菜品金额不能为负()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateCustomItem("老板特调", -1, 1));

        Assert.Contains("金额必须大于 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 临时菜品数量必须为正()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateCustomItem("老板特调", 100, 0));

        Assert.Contains("数量必须是正整数", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// **0 元临时菜必须拒收**。
    /// </summary>
    /// <remarks>
    /// 这条原来是反向断言的（"金额可以为零"），于是界面把"解析失败"兜成 0 元时
    /// 一路畅通：明细里就是"炒饭 0.00"，收款、账实自校验、对账全都看不出异常 ——
    /// 白送一份菜且毫无痕迹。要送菜请用"实收填小"表达，别用 0 元菜。
    /// </remarks>
    [Fact]
    public void 临时菜品金额为零必须拒绝()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateCustomItem("赠送小菜", 0, 1));

        Assert.Contains("金额必须大于 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 临时菜品合法时不抛异常()
    {
        ItemChangeRules.ValidateCustomItem("老板特调", 100, 1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void 订单金额必须大于零(long total)
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateOrderTotal(total));

        Assert.Contains("金额必须大于 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 作废必须填原因()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => ItemChangeRules.ValidateCancelReason("   "));

        Assert.Contains("作废原因", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 作废原因会去掉首尾空白()
    {
        Assert.Equal("客人走了", ItemChangeRules.ValidateCancelReason("  客人走了  "));
    }
}

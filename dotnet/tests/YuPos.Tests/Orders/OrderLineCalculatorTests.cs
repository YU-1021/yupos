using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 有效数量与金额的计算。
///
/// <para>这组用例对应旧版 <c>order-items.js</c> 的 <c>effectiveQty</c> / <c>decorateItems</c>，
/// 以及冒烟测试里"退菜后应收扣减""加菜行被退后有效数量扣减"等断言。</para>
///
/// <para><b>重点回归</b>：加菜行也必须扣减退菜数。早期实现只把退菜数算给原始行，
/// 导致"退了加菜金额却不变"，看起来像退不掉 —— 这是用户实际报过的缺陷。</para>
/// </summary>
public class OrderLineCalculatorTests
{
    [Fact]
    public void 原始行_未退菜时有效数量等于原数量()
    {
        var set = OrderLineCalculator.Decorate([Item.Normal(1, "小炒肉", 2800, 2)]);

        var line = set.Lines.Single();
        Assert.Equal(2, line.EffectiveQty);
        Assert.Equal(0, line.VoidedQty);
        Assert.Equal(5600, line.EffectiveAmountCent);
        Assert.Equal(5600, set.Summary.TotalCent);
    }

    [Fact]
    public void 原始行_退菜后有效数量与金额都扣减()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 3),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1)
        ]);

        var normal = set.Lines.Single(l => l.IsNormal);
        Assert.Equal(1, normal.VoidedQty);
        Assert.Equal(2, normal.EffectiveQty);
        Assert.Equal(5600, normal.EffectiveAmountCent);

        // 退菜行自身不计入应收
        var voidRow = set.Lines.Single(l => l.IsVoid);
        Assert.Equal(0, voidRow.EffectiveQty);
        Assert.Equal(0, voidRow.EffectiveAmountCent);

        Assert.Equal(5600, set.Summary.TotalCent);
    }

    /// <summary>
    /// 这是修过的真实缺陷：加菜行不扣减退菜数，会让"退加菜"看起来无效。
    /// </summary>
    [Fact]
    public void 加菜行_退菜后有效数量必须扣减()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Add(2, "拍黄瓜", 1200, 2),
            Item.Void(3, refItemId: 2, "拍黄瓜", 1200, 1)
        ]);

        var add = set.Lines.Single(l => l.IsAddition);
        Assert.Equal(1, add.VoidedQty);
        Assert.Equal(1, add.EffectiveQty);
        Assert.Equal(1200, add.EffectiveAmountCent);

        // 2800 + 1200（不是 2800 + 2400）
        Assert.Equal(4000, set.Summary.TotalCent);
    }

    [Fact]
    public void 加菜行_被退光后有效数量为零()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Add(2, "拍黄瓜", 1200, 2),
            Item.Void(3, refItemId: 2, "拍黄瓜", 1200, 1),
            Item.Void(4, refItemId: 2, "拍黄瓜", 1200, 1)
        ]);

        var add = set.Lines.Single(l => l.IsAddition);
        Assert.Equal(2, add.VoidedQty);
        Assert.Equal(0, add.EffectiveQty);
        Assert.Equal(2800, set.Summary.TotalCent);
    }

    [Fact]
    public void 退菜数超过原数量时有效数量归零而不为负()
    {
        // 现实中不该出现（有份数校验拦着），但历史脏数据可能有
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 5)
        ]);

        Assert.Equal(0, set.Lines.Single(l => l.IsNormal).EffectiveQty);
        Assert.Equal(0, set.Summary.TotalCent);
    }

    [Fact]
    public void 退菜行不参与被退统计()
    {
        // 退菜行的 ref_item_id 指向别人；它自己不该被算进"被退"
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 2),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1)
        ]);

        Assert.Equal(0, set.Lines.Single(l => l.IsVoid).VoidedQty);
    }

    [Fact]
    public void 汇总按类型分别计数()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Normal(2, "米饭", 300, 3),
            Item.Add(3, "拍黄瓜", 1200, 1),
            Item.Void(4, refItemId: 3, "拍黄瓜", 1200, 1)
        ]);

        Assert.Equal(2, set.Summary.NormalCount);
        Assert.Equal(1, set.Summary.AddCount);
        Assert.Equal(1, set.Summary.VoidCount);
        Assert.Equal(2, set.Normal.Count);
        Assert.Single(set.Additions);
        Assert.Single(set.Voids);
        Assert.Equal(3, set.Effective.Count); // 不含退菜留痕
    }

    [Fact]
    public void 汇总件数为有效件数之和()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 2),
            Item.Normal(2, "米饭", 300, 3),
            Item.Void(3, refItemId: 1, "小炒肉", 2800, 1)
        ]);

        // 小炒肉 2-1=1，米饭 3 → 共 4 件
        Assert.Equal(4, set.Summary.QtyTotal);
    }

    [Fact]
    public void 临时菜品用负seq置顶()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Normal(2, "米饭", 300, 1),
            Item.Normal(3, "老板特调", 8888, 1, isCustom: true, seq: -1)
        ]);

        Assert.Equal("老板特调", set.Lines[0].DishName);
        Assert.Equal("小炒肉", set.Lines[1].DishName);
    }

    [Fact]
    public void 多次加临时菜品时新的排在更前面()
    {
        // 每来一个取当前最小再减一，形成稳定倒序置顶
        var set = OrderLineCalculator.Decorate([
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Normal(2, "第一个特调", 100, 1, isCustom: true, seq: -1),
            Item.Normal(3, "第二个特调", 200, 1, isCustom: true, seq: -2)
        ]);

        Assert.Equal("第二个特调", set.Lines[0].DishName);
        Assert.Equal("第一个特调", set.Lines[1].DishName);
        Assert.Equal("小炒肉", set.Lines[2].DishName);
    }

    [Fact]
    public void 普通行按id升序保持录入顺序()
    {
        var set = OrderLineCalculator.Decorate([
            Item.Normal(3, "第三", 100, 1),
            Item.Normal(1, "第一", 100, 1),
            Item.Normal(2, "第二", 100, 1)
        ]);

        Assert.Equal(["第一", "第二", "第三"], set.Lines.Select(l => l.DishName));
    }

    [Fact]
    public void 空明细得到全零汇总()
    {
        var set = OrderLineCalculator.Decorate([]);

        Assert.Empty(set.Lines);
        Assert.Equal(0, set.Summary.TotalCent);
        Assert.Equal(0, set.Summary.QtyTotal);
    }

    [Theory]
    [InlineData(ItemChangeType.Normal, 2, 0, 2)]
    [InlineData(ItemChangeType.Normal, 2, 1, 1)]
    [InlineData(ItemChangeType.Normal, 2, 2, 0)]
    [InlineData(ItemChangeType.Add, 3, 1, 2)]
    [InlineData(ItemChangeType.Void, 5, 0, 0)]
    public void 单行有效数量规则(string changeType, long qty, long voided, long expected)
    {
        var row = changeType switch
        {
            ItemChangeType.Add => Item.Add(1, "菜", 100, qty),
            ItemChangeType.Void => Item.Void(1, 9, "菜", 100, qty),
            _ => Item.Normal(1, "菜", 100, qty)
        };

        Assert.Equal(expected, OrderLineCalculator.EffectiveQty(row, voided));
    }
}

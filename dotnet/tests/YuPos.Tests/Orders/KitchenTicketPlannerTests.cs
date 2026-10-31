using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 出单规划。对应旧版 <c>planKitchenTickets</c> 与冒烟测试里的出单断言。
///
/// <para>这里的每条规则都对应一个踩过的坑，所以用例写得比较细 ——
/// 出单错的代价是"厨房多做一道已取消的菜"或"客人加的菜没人做"。</para>
/// </summary>
public class KitchenTicketPlannerTests
{
    private static KitchenTicketPlan Plan(params OrderItem[] items) =>
        KitchenTicketPlanner.Plan(OrderLineCalculator.Decorate(items));

    [Fact]
    public void 首单_取尚未派发的原始行()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 2, printedQty: 0),
            Item.Normal(2, "米饭", 300, 3, printedQty: 0));

        Assert.Equal(2, plan.Normal.Count);
        Assert.Empty(plan.Additions);
        Assert.Empty(plan.Voids);
        Assert.False(plan.IsEmpty);
    }

    [Fact]
    public void 首单_已全部派发的原始行不再出()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 2, printedQty: 2),
            Item.Normal(2, "米饭", 300, 3, printedQty: 0));

        Assert.Single(plan.Normal);
        Assert.Equal("米饭", plan.Normal[0].DishName);
    }

    [Fact]
    public void 首单_部分派发时仍会出_边界的整行取数由调用方决定()
    {
        // printed_qty < qty 即视为"还有没派发的"，要出单
        var plan = Plan(Item.Normal(1, "小炒肉", 2800, 3, printedQty: 1));

        Assert.Single(plan.Normal);
    }

    /// <summary>用户实际报过：菜单里勾了「不参与厨房打印」的菜（酒水）仍被送进厨房。</summary>
    [Fact]
    public void 不参与厨房打印的菜不进厨房单()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printKitchen: true),
            Item.Normal(2, "冰镇啤酒", 600, 2, printKitchen: false));

        Assert.Single(plan.Normal);
        Assert.Equal("小炒肉", plan.Normal[0].DishName);
    }

    [Fact]
    public void 临时菜品不进厨房单()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1),
            Item.Normal(2, "老板特调", 8888, 1, isCustom: true, seq: -1));

        Assert.Single(plan.Normal);
        Assert.Equal("小炒肉", plan.Normal[0].DishName);
    }

    [Fact]
    public void 加菜单只取未生成过工单的加菜行()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "拍黄瓜", 1200, 1, printedTicketId: null),
            Item.Add(3, "花生米", 800, 1, printedTicketId: 77));

        Assert.Single(plan.Additions);
        Assert.Equal("拍黄瓜", plan.Additions[0].DishName);
    }

    [Fact]
    public void 退菜单取未生成过工单的退菜行()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 2, printedQty: 2),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1));

        Assert.Single(plan.Voids);
        Assert.Equal("小炒肉", plan.Voids[0].DishName);
    }

    /// <summary>加菜被退光了就不该再通知厨房，否则厨房会做一道已经取消的菜。</summary>
    [Fact]
    public void 被退光的加菜行不进加菜单()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "拍黄瓜", 1200, 2),
            Item.Void(3, refItemId: 2, "拍黄瓜", 1200, 2));

        Assert.Empty(plan.Additions);
        Assert.Single(plan.Voids);
    }

    [Fact]
    public void 部分被退的加菜行仍进加菜单()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "拍黄瓜", 1200, 2),
            Item.Void(3, refItemId: 2, "拍黄瓜", 1200, 1));

        Assert.Single(plan.Additions);
        Assert.Equal(1, plan.Additions[0].EffectiveQty);
    }

    /// <summary>同一次操作里的多个菜合成一批，避免"连着加三个菜蹦三张纸"。</summary>
    [Fact]
    public void 同批次的加菜合成一张单()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "拍黄瓜", 1200, 1, changedAt: "2026-10-31 12:05:00"),
            Item.Add(3, "花生米", 800, 1, changedAt: "2026-10-31 12:05:00"));

        Assert.Equal(2, plan.Additions.Count);
    }

    [Fact]
    public void 多批次混杂时只保留最新一批()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "旧的加菜", 100, 1, changedAt: "2026-10-31 12:05:00"),
            Item.Add(3, "新的加菜A", 200, 1, changedAt: "2026-10-31 12:30:00"),
            Item.Add(4, "新的加菜B", 300, 1, changedAt: "2026-10-31 12:30:00"));

        Assert.Equal(2, plan.Additions.Count);
        Assert.DoesNotContain(plan.Additions, l => l.DishName == "旧的加菜");
    }

    /// <summary>
    /// 回归：没有时间戳的变更行（历史数据/手工写入的库）必须保留。
    /// 早期实现按时间戳排序后只留最新一批，把这些行排在最前而静默丢弃 ——
    /// 结果是这些变更永远送不到厨房，是漏打而不是去重。
    /// </summary>
    [Fact]
    public void 没有时间戳的变更行必须保留()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Add(2, "无时间戳的加菜", 100, 1, changedAt: null),
            Item.Add(3, "有批次的加菜", 200, 1, changedAt: "2026-10-31 12:30:00"));

        Assert.Equal(2, plan.Additions.Count);
        Assert.Contains(plan.Additions, l => l.DishName == "无时间戳的加菜");
    }

    [Fact]
    public void 没有任何要出的内容时计划为空()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 1, printedQty: 1),
            Item.Normal(2, "冰镇啤酒", 600, 1, printKitchen: false, printedQty: 0));

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.RowIds);
    }

    [Fact]
    public void 计划涵盖三类工单的全部行id()
    {
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 2, printedQty: 0),
            Item.Add(2, "拍黄瓜", 1200, 1),
            Item.Void(3, refItemId: 1, "小炒肉", 2800, 1));

        Assert.Equal([1L, 2L, 3L], plan.RowIds.OrderBy(x => x));
    }

    [Fact]
    public void 已派发的原始行不因退菜而重回首单()
    {
        // 首单已打完，之后退了一份：不该再出首单（退菜单会通知厨房）
        var plan = Plan(
            Item.Normal(1, "小炒肉", 2800, 2, printedQty: 2),
            Item.Void(2, refItemId: 1, "小炒肉", 2800, 1));

        Assert.Empty(plan.Normal);
        Assert.Single(plan.Voids);
    }
}

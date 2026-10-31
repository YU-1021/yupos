namespace YuPos.Domain.Entities;

/// <summary>明细行类型。追加式留痕，永远不物理删除行。</summary>
/// <remarks>
/// 类名带 <c>Item</c> 前缀是为了避开 <see cref="OrderItem.ChangeType"/> 属性 ——
/// 属性名 <c>ChangeType</c> 是这张表最自然的叫法，不该为了给常量类让路而改坏它。
/// </remarks>
public static class ItemChangeType
{
    /// <summary>原始行（开单时写入）</summary>
    public const string Normal = "NORMAL";

    /// <summary>加菜行（每次加菜追加一行，可单独出加菜单）</summary>
    public const string Add = "ADD";

    /// <summary>退菜留痕行（有效数量恒为 0，仅用于出退菜单与审计）</summary>
    public const string Void = "VOID";
}

/// <summary>
/// 订单明细。对应表 <c>order_item</c>。
/// </summary>
/// <remarks>
/// <para>
/// 这是全库最需要小心的一张表。设计要点（都是踩坑换来的，不要"优化"掉）：
/// </para>
/// <list type="bullet">
///   <item>开单后<b>不修改、不删除</b>原始行，加菜/退菜都<b>追加</b>新行；</item>
///   <item>原始行有效数量 = <c>Qty - 已退份数</c>；加菜行 = <c>ChangeQty - 已退份数</c>
///     （<b>加菜也能被退</b>，早期只扣原始行导致"退了加菜金额却不变"）；</item>
///   <item>退菜行用 <see cref="RefItemId"/> 指向被退的那一行，便于追溯；</item>
///   <item>临时菜品用负 <see cref="Seq"/> 置顶，且不进厨房单。</item>
/// </list>
/// </remarks>
public sealed class OrderItem
{
    public long Id { get; set; }

    public long OrderId { get; set; }

    public long? DishId { get; set; }

    /// <summary>菜名快照：菜品改名或删除后，历史小票仍要正确</summary>
    public string DishName { get; set; } = string.Empty;

    public long? CategoryId { get; set; }

    /// <summary>分类名快照（出菜单按分类分组要靠它）</summary>
    public string? CategoryName { get; set; }

    /// <summary>成交单价，单位「分」（快照，不受后续调价影响）</summary>
    public long PriceCent { get; set; }

    /// <summary>原始数量。退菜不修改这个值，只追加退菜行</summary>
    public long Qty { get; set; } = 1;

    public long AmountCent { get; set; }

    /// <summary>下单时的单位快照（份 / 斤 / 例）。小票上按它显示数量单位</summary>
    public string Unit { get; set; } = "份";

    /// <summary>菜品备注（少辣 / 免葱），会打到厨房单上</summary>
    public string? Remark { get; set; }

    /// <summary>该菜是否参与厨房打印</summary>
    public bool PrintKitchen { get; set; } = true;

    public long? KitchenPrinterId { get; set; }

    /// <summary>已派发到厨房的数量。支持"加菜只打增量"</summary>
    /// <remarks>
    /// 注意两级语义不要混：<c>PrintedQty</c> 表示"已派发"（即使投递失败也写，
    /// 避免无限重出），<c>ChangePrinted</c> 表示"确实送到过厨房"。
    /// </remarks>
    public long PrintedQty { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    /// <summary>行类型，见 <see cref="ItemChangeType"/></summary>
    public string ChangeType { get; set; } = ItemChangeType.Normal;

    /// <summary>变更份数：ADD=本次加了几份；VOID=本次退了几份</summary>
    public long ChangeQty { get; set; }

    /// <summary>整单展示顺序：临时菜品用负数置顶，其余按 0（再按 id）</summary>
    public long Seq { get; set; }

    /// <summary>临时自定义菜品（菜单里没有，手工输入名称与金额）</summary>
    public bool IsCustom { get; set; }

    /// <summary>退菜行指向被退的那一行</summary>
    public long? RefItemId { get; set; }

    /// <summary>变更厨房小票是否确实送出过（原始行由 <see cref="PrintedQty"/> 记录）</summary>
    public bool ChangePrinted { get; set; }

    /// <summary>最近一次变更的操作员（满足"退菜需记录操作员"）</summary>
    public long? ChangedBy { get; set; }

    public string? ChangedAt { get; set; }

    /// <summary>变更行归属的厨房工单；用于判断"这批变更是否已经出过单"</summary>
    public long? PrintedTicketId { get; set; }

    /// <summary>加菜单是否已打给顾客（与厨房单是两条独立流程，故不共用上面的字段）</summary>
    public bool SlipPrinted { get; set; }
}

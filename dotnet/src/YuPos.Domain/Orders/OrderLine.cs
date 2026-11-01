using YuPos.Domain.Entities;

namespace YuPos.Domain.Orders;

/// <summary>
/// 一行明细 + 算出来的"有效数量 / 有效金额"。
/// </summary>
/// <remarks>
/// <para>
/// 为什么不把这些算出来的字段直接加到 <see cref="OrderItem"/> 实体上：
/// 那样实体就与表结构不再一一对应（多出没有列的属性），
/// P1 里那道"实体属性 ↔ 表列双向校验"的守卫会失效。
/// 用独立的领域类型承载计算结果，实体保持纯粹的持久化形状。
/// </para>
/// <para>有效数量的算法见 <see cref="OrderLineCalculator"/>。</para>
/// </remarks>
public sealed class OrderLine
{
    internal OrderLine(OrderItem item, long voidedQty, long effectiveQty)
    {
        Item = item;
        VoidedQty = voidedQty;
        EffectiveQty = effectiveQty;
        EffectiveAmountCent = item.PriceCent * effectiveQty;
    }

    /// <summary>原始明细行</summary>
    public OrderItem Item { get; }

    /// <summary>这一行被退了几份（退菜留痕行自身恒为 0）</summary>
    public long VoidedQty { get; }

    /// <summary>有效数量：退菜不计、加菜计入</summary>
    public long EffectiveQty { get; }

    /// <summary>有效金额（分）= 单价 × 有效数量</summary>
    public long EffectiveAmountCent { get; }

    public long Id => Item.Id;

    public long OrderId => Item.OrderId;

    public string DishName => Item.DishName;

    public string? CategoryName => Item.CategoryName;

    public long PriceCent => Item.PriceCent;

    /// <summary>单位（份 / 斤 / 瓶）。小票与厨房单上的数量都要带它</summary>
    public string Unit => string.IsNullOrWhiteSpace(Item.Unit) ? "份" : Item.Unit;

    public string? Remark => Item.Remark;

    public string ChangeType => Item.ChangeType;

    public bool IsCustom => Item.IsCustom;

    public bool PrintKitchen => Item.PrintKitchen;

    public long? KitchenPrinterId => Item.KitchenPrinterId;

    public long PrintedQty => Item.PrintedQty;

    public long? PrintedTicketId => Item.PrintedTicketId;

    /// <summary>这一行的厨房处理是否已了结（加菜/退菜用；退菜不出纸，只标它）</summary>
    public bool ChangePrinted => Item.ChangePrinted;

    public string? ChangedAt => Item.ChangedAt;

    /// <summary>是否为退菜留痕行</summary>
    public bool IsVoid => ChangeType == ItemChangeType.Void;

    /// <summary>是否为加菜行</summary>
    public bool IsAddition => ChangeType == ItemChangeType.Add;

    /// <summary>是否为原始行</summary>
    public bool IsNormal => ChangeType == ItemChangeType.Normal;

    /// <summary>
    /// 展示顺序键：临时菜品用负数置顶（越小越靠前），其余按 id。
    /// </summary>
    /// <remarks>
    /// 之所以用负数而不是"排在最前的标志位"：多次加临时菜品时，
    /// 每来一个取当前最小再减一，自然形成稳定的倒序置顶，不需要重排整单。
    /// </remarks>
    public long SortKey => Item.Seq != 0 ? Item.Seq : Item.Id;
}

/// <summary>整单汇总。</summary>
/// <param name="TotalCent">应收合计（分）= 所有有效金额之和</param>
/// <param name="QtyTotal">有效件数合计</param>
/// <param name="NormalCount">原始行条数</param>
/// <param name="AddCount">加菜行条数</param>
/// <param name="VoidCount">退菜留痕行条数</param>
public readonly record struct OrderSummary(
    long TotalCent,
    long QtyTotal,
    int NormalCount,
    int AddCount,
    int VoidCount);

/// <summary>一张单的全部明细（已算好有效数量/金额）与汇总。</summary>
public sealed class OrderLineSet
{
    internal OrderLineSet(IReadOnlyList<OrderLine> lines, OrderSummary summary)
    {
        Lines = lines;
        Summary = summary;
        Normal = lines.Where(l => l.IsNormal).ToArray();
        Additions = lines.Where(l => l.IsAddition).ToArray();
        Voids = lines.Where(l => l.IsVoid).ToArray();
        Effective = lines.Where(l => !l.IsVoid).ToArray();
    }

    /// <summary>全部明细，按展示顺序（临时菜品置顶）</summary>
    public IReadOnlyList<OrderLine> Lines { get; }

    /// <summary>原始行</summary>
    public IReadOnlyList<OrderLine> Normal { get; }

    /// <summary>加菜行</summary>
    public IReadOnlyList<OrderLine> Additions { get; }

    /// <summary>退菜留痕行</summary>
    public IReadOnlyList<OrderLine> Voids { get; }

    /// <summary>有效行（不含退菜留痕）</summary>
    public IReadOnlyList<OrderLine> Effective { get; }

    public OrderSummary Summary { get; }
}

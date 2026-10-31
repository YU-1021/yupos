using YuPos.Domain.Entities;

namespace YuPos.Domain.Orders;

/// <summary>
/// 按"追加式留痕"模型算出每行的有效数量与金额，并汇总整单。
///
/// <para><b>模型（大排档实际场景，改之前先读完）</b></para>
/// <list type="table">
///   <item>
///     <term><c>NORMAL</c> 原始行</term>
///     <description>有效数量 = <c>Qty - 已退份数</c></description>
///   </item>
///   <item>
///     <term><c>ADD</c> 加菜行</term>
///     <description>有效数量 = <c>ChangeQty - 已退份数</c>。
///       <b>加菜也能被退</b> —— 客人后加的菜同样可能不要。</description>
///   </item>
///   <item>
///     <term><c>VOID</c> 退菜行</term>
///     <description>有效数量恒为 0，只是留痕（用于出退菜单与审计）</description>
///   </item>
/// </list>
///
/// <para>
/// <b>为什么加菜行必须扣减退菜数</b>：早期实现只把退菜数算给原始行，
/// 导致"退了加菜金额却不变"，看起来像退不掉。这是修过的真实缺陷，
/// 对应旧版 <c>order-items.js</c> 的 <c>effectiveQty</c>。
/// </para>
///
/// <para>
/// <b>为什么不物理删除行</b>：厨房可能已经按原单出过菜，
/// 直接删掉会让"退了什么、退了几份、谁退的"彻底丢失。
/// </para>
/// </summary>
public static class OrderLineCalculator
{
    /// <summary>把原始明细行整成带有效数量/金额的 <see cref="OrderLineSet"/></summary>
    /// <param name="items">同一订单的全部明细行（顺序不限，内部会排序）</param>
    public static OrderLineSet Decorate(IEnumerable<OrderItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var rows = items.ToArray();

        // 先把"每一行被退了几份"统计出来：退菜留痕行用 ref_item_id 指向被退的行。
        // 原始行与加菜行都要参与统计 —— 只算原始行就是上面说的那个缺陷。
        var voidedByRef = new Dictionary<long, long>();
        foreach (var row in rows)
        {
            if (row.ChangeType != ItemChangeType.Void || row.RefItemId is null)
            {
                continue;
            }

            var reference = row.RefItemId.Value;
            var qty = Math.Max(0, row.ChangeQty);
            voidedByRef[reference] = voidedByRef.GetValueOrDefault(reference) + qty;
        }

        var lines = new List<OrderLine>(rows.Length);
        foreach (var row in rows)
        {
            // 退菜留痕行自身不参与"被退"统计
            var voided = row.ChangeType == ItemChangeType.Void
                ? 0
                : voidedByRef.GetValueOrDefault(row.Id);

            lines.Add(new OrderLine(row, voided, EffectiveQty(row, voided)));
        }

        // 展示顺序：临时菜品置顶（负 seq），其余按 id —— 与原单录入顺序一致
        lines.Sort(static (a, b) => a.SortKey.CompareTo(b.SortKey));

        var summary = new OrderSummary(
            TotalCent: lines.Sum(static l => l.EffectiveAmountCent),
            QtyTotal: lines.Sum(static l => l.EffectiveQty),
            NormalCount: lines.Count(static l => l.IsNormal),
            AddCount: lines.Count(static l => l.IsAddition),
            VoidCount: lines.Count(static l => l.IsVoid));

        return new OrderLineSet(lines, summary);
    }

    /// <summary>单行有效数量</summary>
    public static long EffectiveQty(OrderItem row, long voidedQty)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.ChangeType == ItemChangeType.Void)
        {
            // 退菜行是留痕，本身不计入应收
            return 0;
        }

        var qty = row.ChangeType == ItemChangeType.Add
            ? Math.Max(0, row.ChangeQty)
            : Math.Max(0, row.Qty);

        return Math.Max(0, qty - Math.Max(0, voidedQty));
    }
}

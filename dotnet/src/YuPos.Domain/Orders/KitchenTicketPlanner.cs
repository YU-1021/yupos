namespace YuPos.Domain.Orders;

/// <summary>工单计划：三类工单各自要打哪些明细行。</summary>
public sealed class KitchenTicketPlan
{
    internal KitchenTicketPlan(
        IReadOnlyList<OrderLine> normal,
        IReadOnlyList<OrderLine> add,
        IReadOnlyList<OrderLine> @void)
    {
        Normal = normal;
        Additions = add;
        Voids = @void;
    }

    /// <summary>首单要打的原始行（只含尚未派发的部分）</summary>
    public IReadOnlyList<OrderLine> Normal { get; }

    /// <summary>加菜单要打的加菜行</summary>
    public IReadOnlyList<OrderLine> Additions { get; }

    /// <summary>退菜单要打的退菜留痕行</summary>
    public IReadOnlyList<OrderLine> Voids { get; }

    /// <summary>是否没有任何要出的内容</summary>
    public bool IsEmpty => Normal.Count == 0 && Additions.Count == 0 && Voids.Count == 0;

    /// <summary>本计划会覆盖到的明细行 id（打印成功后用它回写工单归属）</summary>
    public IReadOnlyList<long> RowIds =>
        Normal.Concat(Additions).Concat(Voids).Select(static l => l.Id).ToArray();
}

/// <summary>
/// 出单规划：决定"这一次出厨房单，每类工单分别包含哪些明细"。
///
/// <para><b>两类明细永远不进厨房单</b>（<c>is_custom</c> / <c>print_kitchen = 0</c>）：</para>
/// <list type="bullet">
///   <item>临时菜品：菜单里没有的菜，让厨房口头确认比打单更可靠；</item>
///   <item>「不参与厨房打印」的菜：酒水、预包装食品这类不需要后厨做的。</item>
/// </list>
/// <para>
/// 注意区分：<b>这两类菜仍然要出现在出菜单/加菜单上</b>（服务员一样要送上桌），
/// 只是不送厨房。旧版曾把非厨房菜误算进厨房单并标记"已出单"，
/// 所以 <c>print_kitchen</c> 的过滤是踩过坑才有的。
/// </para>
///
/// <para><b>三类工单的取数规则</b></para>
/// <list type="bullet">
///   <item><b>首单</b>：只取尚未派发的部分（<c>printed_qty &lt; qty</c>）。
///     <c>printed_qty</c> 表示"已派发"，即使投递失败也写 ——
///     这样连续失败不会无限重出，而是留在工单列表里由收银员补打。</item>
///   <item><b>加菜单 / 退菜单</b>：取还没生成过工单的变更行；
///     加菜行若已被退光（有效数量 ≤ 0）则跳过 —— 否则厨房会做一道已经取消的菜。</item>
///   <item><b>同批合并</b>：同一次操作（<c>changed_at</c> 相同）的多个菜合成一张单，
///     避免"连着加了三个菜蹦三张纸"。多批混杂时只取最新一批，
///     旧批交给收银员补打，避免历史变更反复送厨房。
///     <b>没有时间戳的行必须一并带上</b> —— 否则会被当成"最旧的一批"而静默丢掉，那是漏打。</item>
/// </list>
/// </summary>
public static class KitchenTicketPlanner
{
    public static KitchenTicketPlan Plan(OrderLineSet lineSet)
    {
        ArgumentNullException.ThrowIfNull(lineSet);

        var normal = new List<OrderLine>();
        var add = new List<OrderLine>();
        var @void = new List<OrderLine>();

        foreach (var line in lineSet.Lines)
        {
            // 临时菜品与「不参与厨房打印」的菜不送厨房
            if (line.IsCustom || !line.PrintKitchen)
            {
                continue;
            }

            if (line.IsNormal)
            {
                // **退光的原始行不出单**：EffectiveQty = 0 意味着这一行已经被全部退掉，
                // 账上是 0 元。原来这里只看 PrintedQty（加菜行有 EffectiveQty 判断，原始行没有），
                // 结果"点 2 份 → 全退 → 出单"会打出一张「×1」的首菜单，厨房多做一份。
                if (line.PrintedQty < line.Item.Qty && line.EffectiveQty > 0)
                {
                    normal.Add(line);
                }

                continue;
            }

            if (line.IsAddition || line.IsVoid)
            {
                // 已经处理过的不再重出：
                //   · change_printed —— 厨房这一行的事已经了结
                //     （退菜不出纸，只标这个；见 PrintService.SendKitchen）
                //   · printed_ticket_id —— 已经生成过工单（哪怕那张纸没打出去）
                if (line.ChangePrinted || line.PrintedTicketId is not null)
                {
                    continue;
                }

                // 加菜被退光了就不必再通知厨房加菜
                if (line.IsAddition && line.EffectiveQty <= 0)
                {
                    continue;
                }

                if (line.IsAddition)
                {
                    add.Add(line);
                }
                else
                {
                    @void.Add(line);
                }
            }
        }

        return new KitchenTicketPlan(normal, KeepLatestBatch(add), KeepLatestBatch(@void));
    }

    /// <summary>
    /// 只保留最新一批（同一次操作）。
    /// </summary>
    /// <remarks>
    /// 没有时间戳的行（历史数据、手工写入的库）必须保留：
    /// 早期实现按时间戳排序后只留最新一批，把无时间戳的行排在最前而静默丢弃，
    /// 结果是这些变更永远送不到厨房 —— 是漏打，不是去重。
    /// </remarks>
    private static IReadOnlyList<OrderLine> KeepLatestBatch(List<OrderLine> rows)
    {
        if (rows.Count <= 1)
        {
            return rows;
        }

        var batches = rows
            .Select(static r => r.ChangedAt)
            .Where(static t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static t => t, StringComparer.Ordinal)
            .ToArray();

        if (batches.Length <= 1)
        {
            return rows;
        }

        var latest = batches[^1];
        return rows
            .Where(r => string.IsNullOrEmpty(r.ChangedAt) ||
                        string.Equals(r.ChangedAt, latest, StringComparison.Ordinal))
            .ToArray();
    }
}

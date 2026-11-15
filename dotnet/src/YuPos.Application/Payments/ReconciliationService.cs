using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Payments;

/// <summary>对账发现的问题类型。</summary>
public enum ReconciliationKind
{
    /// <summary>收款结果不明（流水停在 WAITING / TIMEOUT）—— 必须去微信后台核对</summary>
    PaymentUnknown,

    /// <summary>挂单过夜没结账</summary>
    OpenOrder,

    /// <summary>已结账但对不上流水（没流水 / 金额不一致）</summary>
    PaymentMismatch
}

/// <summary>一条对账问题。</summary>
/// <param name="Kind">问题类型</param>
/// <param name="OrderId">订单 id</param>
/// <param name="OrderNo">单号</param>
/// <param name="TableText">桌台（打包/带走也在这里）</param>
/// <param name="Message">给店主看的一句话</param>
/// <param name="Action">该怎么做（别让人只知道"有问题"却不知道干啥）</param>
public sealed record ReconciliationProblem(
    ReconciliationKind Kind,
    long OrderId,
    string OrderNo,
    string TableText,
    string Message,
    string Action)
{
    /// <summary>是不是"钱的事"（这类要优先处理，别的可以等等）</summary>
    public bool IsMoney => Kind != ReconciliationKind.OpenOrder;
}

/// <summary>
/// 对账：把"钱可能不对"的三种情况摆到明面上。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的原因</b>：用户的原话是"没付款当成已付款，这是重大的错误"。
/// 单点上的判定已经做了（只有明确成功才结账、结账后再自校验），
/// 但还差一层<b>全局兜底</b>——有些错不会抛异常，只会安静地把账记歪：
/// </para>
/// <list type="number">
///   <item><b>收款结果不明</b>：写前意图停在 <c>WAITING</c>（收款时断电/崩溃），
///     或 <c>TIMEOUT</c>（没等到结果也撤不了）。钱可能收了也可能没收，
///     <b>只有微信后台能回答</b>。</item>
///   <item><b>挂单过夜</b>：昨天的单还挂在待支付里。多数是忘了结账，
///     少数是"客人走了没付" —— 两种情况店主都得知道。</item>
///   <item><b>账实不符</b>：订单说已收 88，流水里却没有一条成功的，
///     或者流水金额不是 88。这是最安静也最要命的一种。</item>
/// </list>
/// <para>
/// <b>它不自动修任何东西</b>：钱的事不许程序猜。它只负责"让人看见"。
/// </para>
/// <para>
/// <b>只看最近几天</b>：老账早就人工处理过了，把三年前的悬案一直挂在首页，
/// 结果只能是没人再看这一栏。默认窗口 3 天，可调。
/// </para>
/// </remarks>
public sealed class ReconciliationService
{
    /// <summary>默认回看多久</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromDays(3);

    private readonly Repositories _repos;
    private readonly Func<DateTime> _now;

    public ReconciliationService(Repositories repositories, Func<DateTime>? now = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _now = now ?? (() => AppTime.Now);
    }

    /// <summary>
    /// 查出所有对账问题。顺序是"钱的事优先"：结果不明 → 账实不符 → 挂单过夜。
    /// </summary>
    /// <param name="window">回看多久；为空用 <see cref="DefaultWindow"/></param>
    /// <param name="maxPerKind">每类最多返回多少条（首页只要"有几笔"，不需要全量）</param>
    public IReadOnlyList<ReconciliationProblem> Problems(TimeSpan? window = null, int maxPerKind = 50)
    {
        var now = _now();
        var span = window ?? DefaultWindow;
        var from = AppTime.ToDbText(now - span);
        var to = AppTime.ToDbText(now);

        var problems = new List<ReconciliationProblem>();

        problems.AddRange(UnknownPayments(from, maxPerKind));
        problems.AddRange(Mismatches(from, to, maxPerKind));
        problems.AddRange(OpenOrders(now, maxPerKind));

        return problems;
    }

    /// <summary>钱的信息汇总（首页那一行红字用）</summary>
    public ReconciliationSummary Summarize(TimeSpan? window = null)
    {
        var problems = Problems(window);

        return new ReconciliationSummary(
            problems.Count(p => p.Kind == ReconciliationKind.PaymentUnknown),
            problems.Count(p => p.Kind == ReconciliationKind.PaymentMismatch),
            problems.Count(p => p.Kind == ReconciliationKind.OpenOrder));
    }

    // ─────────────────────────── 三类问题 ───────────────────────────

    private IEnumerable<ReconciliationProblem> UnknownPayments(string from, int take)
    {
        foreach (var tx in _repos.PayTransactions.ListUnresolved(from).Take(take))
        {
            var order = _repos.Orders.GetByKey(tx.OrderId);

            yield return new ReconciliationProblem(
                ReconciliationKind.PaymentUnknown,
                tx.OrderId,
                order?.OrderNo ?? tx.OutTradeNo ?? $"#{tx.OrderId}",
                TableNumber.Display(order?.TableNo),
                $"收款结果不明（{tx.PayNo}，{Money.ToYuanWithSymbol(tx.AmountCent)}，状态 {tx.Status}）",
                "到微信商户后台按商户订单号查这一单：付了就补记账，没付就让客人重付。**不要直接重收**");
        }
    }

    private IEnumerable<ReconciliationProblem> Mismatches(string from, string to, int take)
    {
        foreach (var row in _repos.Reconciliation.ListPaymentMismatches(from, to, take))
        {
            var detail = row.SuccessCount == 0
                ? "已结账但没有任何成功流水"
                : $"实收 {Money.ToYuanWithSymbol(row.PaidCent)} 与流水合计 {Money.ToYuanWithSymbol(row.SuccessCent)} 不一致";

            yield return new ReconciliationProblem(
                ReconciliationKind.PaymentMismatch,
                row.OrderId,
                row.OrderNo,
                TableNumber.Display(row.TableNo),
                detail,
                "打开这一单核对金额与支付方式；确认后再决定要不要手工调整（程序不自动改账）");
        }

        // **钱进了、单没了**：订单不是已结账状态，却有一条成功流水。
        // 最常见的是"收款成功后误按作废"，或界面卡住时人又点了作废 ——
        // 这类单不在上面那条 SQL 的视野里（它只看已结账的单），必须单独查。
        foreach (var row in _repos.Reconciliation.ListOrphanPayments(from, to, take))
        {
            yield return new ReconciliationProblem(
                ReconciliationKind.PaymentMismatch,
                row.OrderId,
                row.OrderNo,
                TableNumber.Display(row.TableNo),
                $"这一单不是已结账状态，但收到了 {Money.ToYuanWithSymbol(row.SuccessCent)}"
                + $"（{row.SuccessCount} 条成功流水）",
                "顾客钱已经付了，单却是待支付/已作废。先到微信后台核对，再决定补记账还是退款");
        }
    }

    private IEnumerable<ReconciliationProblem> OpenOrders(DateTime now, int take)
    {
        // "过夜"= 不是今天开的。今天还挂着的单是正常营业状态，不算问题
        var todayStart = now.Date;

        var stale = _repos.Orders.ListPending()
            .Where(o => CreatedBefore(o, todayStart))
            .OrderBy(o => o.Id)
            .Take(take);

        foreach (var order in stale)
        {
            yield return new ReconciliationProblem(
                ReconciliationKind.OpenOrder,
                order.Id,
                order.OrderNo,
                TableNumber.Display(order.TableNo),
                $"挂单没结账（{Money.ToYuanWithSymbol(order.TotalCent)}，开于 {order.CreatedAt}）",
                "到收银台确认这一单：客人还在就继续，走了没付就作废并写明原因");
        }
    }

    /// <summary>
    /// 这一单是不是在指定时刻之前开的。
    /// </summary>
    /// <remarks>
    /// 库里时间是 <c>yyyy-MM-dd HH:mm:ss</c> 文本，按字符串比较即可；
    /// 解析失败时<b>当作"今天开的"</b>（不进提醒）—— 宁可漏提醒一条，
    /// 也不要因为一行脏数据把首页刷满假警报。
    /// </remarks>
    private static bool CreatedBefore(Order order, DateTime moment)
    {
        if (DateTime.TryParse(
                order.CreatedAt,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var createdAt))
        {
            return createdAt < moment;
        }

        return false;
    }
}

/// <summary>对账计数（首页红字用）。</summary>
/// <param name="UnknownPayments">收款结果不明的笔数</param>
/// <param name="Mismatches">账实不符的笔数</param>
/// <param name="OpenOrders">挂单过夜的笔数</param>
public readonly record struct ReconciliationSummary(
    int UnknownPayments,
    int Mismatches,
    int OpenOrders)
{
    /// <summary>总条数</summary>
    public int Total => UnknownPayments + Mismatches + OpenOrders;

    /// <summary>有没有"钱的事"（要优先处理）</summary>
    public bool HasMoneyIssue => UnknownPayments + Mismatches > 0;
}

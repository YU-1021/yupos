using YuPos.Application.Common;
using YuPos.Application.Payments;
using YuPos.Application.Printing;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.App.Services;

/// <summary>
/// 一次告警快照（顶栏红字与自检面板都用它）。
/// </summary>
/// <param name="UnknownPayments">收款结果不明的笔数</param>
/// <param name="Mismatches">账实不符的笔数</param>
/// <param name="OpenOrders">挂单过夜的笔数</param>
/// <param name="PrintFailed">厨房单"未送达"的张数</param>
/// <param name="PrintUnconfirmed">厨房单"已提交未确认"的张数</param>
/// <param name="RecentEvents">最近的关键步骤事件（新的在前）</param>
public sealed record AlertSnapshot(
    int UnknownPayments,
    int Mismatches,
    int OpenOrders,
    int PrintFailed,
    int PrintUnconfirmed,
    IReadOnlyList<CriticalEvent> RecentEvents)
{
    /// <summary>钱的问题（优先处理）</summary>
    public int MoneyIssues => UnknownPayments + Mismatches;

    /// <summary>纸的问题</summary>
    public int PrintIssues => PrintFailed + PrintUnconfirmed;

    /// <summary>总条数</summary>
    public int Total => MoneyIssues + OpenOrders + PrintIssues;

    public bool HasAny => Total > 0;

    /// <summary>有没有"钱"的事 —— 这一档要标红，纸的事只是提醒</summary>
    public bool HasMoneyIssue => MoneyIssues > 0;

    /// <summary>
    /// 顶栏那一行红字。
    /// </summary>
    /// <remarks>
    /// 只列<b>有事</b>的那几项，且按严重程度排序（钱在最前）：
    /// 一行字要能在两秒内看懂"现在最该处理什么"。
    /// </remarks>
    public string Headline
    {
        get
        {
            if (!HasAny)
            {
                return string.Empty;
            }

            var parts = new List<string>(5);

            if (UnknownPayments > 0)
            {
                parts.Add($"收款待核对 {UnknownPayments} 笔");
            }

            if (Mismatches > 0)
            {
                parts.Add($"账实不符 {Mismatches} 笔");
            }

            if (PrintFailed > 0)
            {
                parts.Add($"厨房单未送达 {PrintFailed} 张");
            }

            if (PrintUnconfirmed > 0)
            {
                parts.Add($"厨房单未确认 {PrintUnconfirmed} 张");
            }

            if (OpenOrders > 0)
            {
                parts.Add($"挂单过夜 {OpenOrders} 张");
            }

            return "⚠ " + string.Join("　·　", parts) + "　→ 点这里处理";
        }
    }
}

/// <summary>
/// 告警中心：把"出了事但界面不会主动说"的东西攒到一处。
/// </summary>
/// <remarks>
/// <para>
/// <b>它解决的问题</b>：用户的原话是"打印过程失败了，但程序已经显示打印完而无法发现"。
/// 光有服务层的判定不够 —— 判定结果必须<b>当场、显眼</b>地出现，
/// 否则收银员根本不会去翻"打印队列"那一页。
/// </para>
/// <para>
/// 三个来源：
/// </para>
/// <list type="number">
///   <item><b>关键步骤实时事件</b>（<see cref="Raise"/>）：出单/收款一结束就进来，
///     触发 <see cref="Changed"/>，顶栏红条立刻出现。</item>
///   <item><b>待补打的厨房单</b>：进程内存里的工单队列（失败 + 已提交未确认）。</item>
///   <item><b>对账结果</b>：收款结果不明、账实不符、挂单过夜。</item>
/// </list>
/// <para>
/// <b>它自己绝不抛异常</b>：告警是旁路，它挂了不能连累收银。
/// </para>
/// </remarks>
public sealed class AlertCenter
{
    /// <summary>最近事件保留多少条</summary>
    public const int RecentCapacity = 50;

    private readonly object _gate = new();

    private readonly ReconciliationService _reconcile;
    private readonly Func<IReadOnlyList<FailedPrintJob>> _reprints;
    private readonly Func<DateTime> _now;

    private readonly List<CriticalEvent> _events = [];

    public AlertCenter(
        ReconciliationService reconcile,
        Func<IReadOnlyList<FailedPrintJob>> reprints,
        Func<DateTime>? now = null)
    {
        _reconcile = reconcile ?? throw new ArgumentNullException(nameof(reconcile));
        _reprints = reprints ?? throw new ArgumentNullException(nameof(reprints));
        _now = now ?? (() => AppTime.Now);
    }

    /// <summary>有事了（顶栏红条该刷新了）</summary>
    public event Action? Changed;

    /// <summary>
    /// 收下一个关键步骤事件（接给 <see cref="CriticalSink"/>）。
    /// </summary>
    /// <remarks>
    /// <b>只把"不是 Ok"的事件算成提醒</b>：Ok 事件照样留在最近列表里供排障，
    /// 但不该让顶栏闪红 —— 每收一笔钱都闪一次红，红条就没人看了。
    /// </remarks>
    public void Raise(CriticalEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);

        lock (_gate)
        {
            _events.Insert(0, e);

            while (_events.Count > RecentCapacity)
            {
                _events.RemoveAt(_events.Count - 1);
            }
        }

        NotifyChanged();
    }

    /// <summary>取当前告警快照（每次都现算，保证与库/工单队列一致）</summary>
    public AlertSnapshot Snapshot(TimeSpan? window = null)
    {
        var summary = Safe(() => _reconcile.Summarize(window));
        var jobs = Safe(() => _reprints());

        CriticalEvent[] events;

        lock (_gate)
        {
            events = [.. _events];
        }

        return new AlertSnapshot(
            summary.UnknownPayments,
            summary.Mismatches,
            summary.OpenOrders,
            jobs.Count(j => j.Status == TicketStatus.Fail),
            jobs.Count(j => j.Status == TicketStatus.Unconfirmed),
            events);
    }

    /// <summary>手动通知一次"变了"（页面动作之后调用，例如刚补打完）</summary>
    public void NotifyChanged() => Changed?.Invoke();

    // ─────────────────────────── 内部 ───────────────────────────

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "告警是旁路：算不出来就当没有，绝不能因为统计出错让收银台崩掉或误报。")]
    private static T Safe<T>(Func<T> read)
        where T : struct
    {
        try
        {
            return read();
        }
        catch
        {
            return default;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "同上：取不到待补打列表就当没有。")]
    private static IReadOnlyList<FailedPrintJob> Safe(Func<IReadOnlyList<FailedPrintJob>> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return [];
        }
    }
}

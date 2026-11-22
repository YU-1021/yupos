using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Printing;

/// <summary>打印队列的查询条件。</summary>
/// <param name="Status">状态筛选；null / "" / "ALL" 表示不筛</param>
/// <param name="From">起始日（含），null 表示走默认窗口</param>
/// <param name="To">结束日（含），null 表示到此刻</param>
/// <param name="Keyword">工单号 / 订单号 / 桌号 的模糊匹配</param>
/// <param name="Page">第几页（从 1 开始；越界会被夹到有效范围）</param>
/// <param name="PageSize">每页多少行</param>
public sealed record PrintQueueQuery(
    string? Status = null,
    string? From = null,
    string? To = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>
/// 队列汇总。**不受状态筛选影响** —— 顶部要的是"整体有多少张待办"，
/// 跟着筛选变的话，筛到"成功"时会显示待打印 0，看着像没问题。
/// </summary>
public sealed record PrintQueueTotals(
    long All,
    long Pending,
    long Success,
    long Fail,
    long Voided,
    long Unconfirmed = 0)
{
    /// <summary>还需要人处理的张数（待打印 + 失败 + 已提交未确认）</summary>
    /// <remarks>
    /// <b>"已提交未确认"必须算进来</b>：后台收下字节不等于纸出来了，
    /// 不算进来就会出现"队列说没待办、厨房其实少了三张"。
    /// </remarks>
    public long NeedsAttention => Pending + Fail + Unconfirmed;
}

/// <summary>队列里的一行。</summary>
/// <param name="Id">工单 id</param>
/// <param name="CreatedAt">生成时间（库里存的是 yyyy-MM-dd HH:mm:ss 文本）</param>
/// <param name="TicketNo">工单号</param>
/// <param name="OrderNo">订单号（取不到时回退 #订单id）</param>
/// <param name="TableText">桌号（打包带走等也在这里）</param>
/// <param name="PrinterName">打印机名字快照（机器删了也照样显示）</param>
/// <param name="ItemCount">这张单里有多少道菜</param>
/// <param name="ErrMsg">失败原因原文</param>
/// <param name="Status">状态原值（PENDING / SUCCESS / FAIL / VOIDED）</param>
/// <param name="StatusText">状态中文</param>
/// <param name="TypeText">类型中文（首单 / 加菜 / 退菜单）</param>
/// <param name="CanReprint">是否允许重打（见 <see cref="PrintQueueService"/> 的规则）</param>
/// <param name="CanVoid">是否允许标记"不再打"</param>
/// <param name="ReprintBlockedReason">不允许重打时的原因，要直接给人看</param>
public sealed record PrintQueueRow(
    long Id,
    string CreatedAt,
    string TicketNo,
    string OrderNo,
    string TableText,
    string TypeText,
    string? PrinterName,
    long ItemCount,
    string Status,
    string StatusText,
    string? ErrMsg,
    bool CanReprint,
    bool CanVoid,
    string? ReprintBlockedReason)
{
    /// <summary>
    /// 是不是"已提交、还没确认"（而不是明确失败）。
    /// </summary>
    /// <remarks>
    /// 界面上这两种要说不同的话：未确认意味着纸可能已经出来了，
    /// 说成"失败"会让人补打一张，厨房就收到两份同样的单。
    /// 程序会在几秒后回打印后台核对，出来就自动转成"已打印"。
    /// </remarks>
    public bool IsUnconfirmed => string.Equals(Status, TicketStatus.Unconfirmed, StringComparison.Ordinal);
}

/// <summary>队列查询结果（分页）。</summary>
public sealed record PrintQueueResult(
    IReadOnlyList<PrintQueueRow> Rows,
    PrintQueueTotals Totals,
    int Page,
    int PageSize)
{
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Totals.All / (double)PageSize));

    public bool HasPrevious => Page > 1;

    public bool HasNext => Page < PageCount;

    public string PageText => $"第 {Page} / {PageCount} 页";
}

/// <summary>批量重打的结果。</summary>
/// <param name="Ok">成功张数</param>
/// <param name="Failed">失败张数</param>
/// <param name="Failures">每张失败的原因（用于回显）</param>
public sealed record ReprintAllResult(int Ok, int Failed, IReadOnlyList<string> Failures)
{
    public string Message => Failed == 0
        ? $"已补打 {Ok} 张，全部成功"
        : $"已补打 {Ok} 张，仍有 {Failed} 张失败";
}

/// <summary>
/// 打印队列：查看与治理 <c>print_ticket</c>（厨房工单）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它管的是什么</b>：每次「出单 / 加菜 / 退菜」向厨房送一张纸都会落一行工单，
/// 状态是 PENDING → SUCCESS / FAIL。这个服务把这些工单整理成能看、能筛、能处置的队列。
/// </para>
/// <para>
/// <b>它不管什么</b>：消费小票<b>不建工单</b>（只写打印日志），补打小票在订单管理页，
/// 所以队列里出现的一律是厨房单。
/// </para>
/// <para>
/// <b>重打规则（本模块的核心业务判断）</b>：
/// </para>
/// <list type="bullet">
///   <item><b>成功的厨房单不许重打</b> —— 后厨会重复出菜，多做一份真金白银的损耗；</item>
///   <item>失败的单可以重打（这正是它存在的意义）；</item>
///   <item>还没有结果（PENDING）的先别动，有可能正在打；</item>
///   <item>已标记"不再打"（VOIDED）的保持安静。</item>
/// </list>
/// <para>
/// <b>不做自动重试</b>：机器不许偷偷重打，否则可能连出十张纸而没人知道。
/// 重打必须是人点的。
/// </para>
/// </remarks>
public sealed class PrintQueueService
{
    /// <summary>默认只看最近多少天</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromDays(7);

    private readonly Repositories _repos;
    private readonly PrintService _printing;
    private readonly Func<DateTime> _now;

    public PrintQueueService(Repositories repositories, PrintService printing, Func<DateTime>? now = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _printing = printing ?? throw new ArgumentNullException(nameof(printing));
        _now = now ?? (() => AppTime.Now);
    }

    // ─────────────────────────── 查询 ───────────────────────────

    /// <summary>按条件查队列。</summary>
    public PrintQueueResult Query(PrintQueueQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var status = NormalizeStatus(query.Status);
        var pageSize = query.PageSize <= 0 ? 50 : query.PageSize;

        // 队列是内存数据、只看"当下这批"，不做日期窗口
        var (from, to) = (string.Empty, "9999-12-31 23:59:59");

        // 先把"日期 + 关键字"筛出来（汇总与列表共用这一层）
        var scoped = _repos.PrintTickets.All()
            .Where(t => string.CompareOrdinal(t.CreatedAt, from) >= 0)
            .Where(t => string.CompareOrdinal(t.CreatedAt, to) <= 0)
            .ToList();

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var key = query.Keyword.Trim();
            scoped =
            [
                .. scoped.Where(t => Matches(t, key))
            ];
        }

        var totals = new PrintQueueTotals(
            scoped.Count,
            scoped.Count(t => t.Status == TicketStatus.Pending),
            scoped.Count(t => t.Status == TicketStatus.Success),
            scoped.Count(t => t.Status == TicketStatus.Fail),
            scoped.Count(t => t.Status == TicketStatus.Voided),
            scoped.Count(t => t.Status == TicketStatus.Unconfirmed));

        // 状态筛选只影响列表，不影响汇总
        var filtered = status is null ? scoped : scoped.Where(t => t.Status == status).ToList();

        var ordered = filtered.OrderByDescending(t => t.Id).ToList();

        var pageCount = Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)pageSize));
        var page = Math.Clamp(query.Page <= 0 ? 1 : query.Page, 1, pageCount);

        var rows = ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ToRow)
            .ToList();

        return new PrintQueueResult(rows, totals, page, pageSize);
    }

    /// <summary>最近一条失败工单（自检面板跳转时用来定位）</summary>
    public long? LatestFailedId() =>
        _repos.PrintTickets.All()
            .Where(t => t.Status == TicketStatus.Fail)
            .OrderByDescending(t => t.Id)
            .Select(t => (long?)t.Id)
            .FirstOrDefault();

    // ─────────────────────────── 处置 ───────────────────────────

    /// <summary>重打一张工单（复用原工单，成功后状态转 SUCCESS）。</summary>
    public PrintOutcome Reprint(long ticketId, long operatorId)
    {
        var ticket = Require(ticketId);

        // 规则在这里再挡一次：界面置灰可能被绕过（比如快捷键），服务层是最后一道
        var blocked = ReprintBlockedReason(ticket);
        if (blocked is not null)
        {
            throw new DomainValidationException(blocked);
        }

        return _printing.ReprintTicket(ticketId, operatorId);
    }

    /// <summary>标记"这张不再打"。**只改状态、不删记录** —— 历史要留。</summary>
    public void Void(long ticketId)
    {
        var ticket = Require(ticketId);

        if (ticket.Status == TicketStatus.Success)
        {
            throw new DomainValidationException("这张已经打成功了，没有需要作废的东西");
        }

        if (ticket.Status == TicketStatus.Voided)
        {
            return;
        }

        ticket.Status = TicketStatus.Voided;
        ticket.ErrMsg = "人工标记：不再补打";

        _repos.PrintTickets.Update(ticket, ticketId);
    }

    /// <summary>把所有失败工单标记为不再打（收银台"这批我不打了"）。</summary>
    public int VoidAllFailed()
    {
        var failed = _repos.PrintTickets.All()
            .Where(t => t.Status is TicketStatus.Fail or TicketStatus.Unconfirmed)
            .ToList();

        foreach (var ticket in failed)
        {
            ticket.Status = TicketStatus.Voided;
            ticket.ErrMsg = "人工标记：不再补打";
            _repos.PrintTickets.Update(ticket, ticket.Id);
        }

        return failed.Count;
    }

    /// <summary>把失败的单逐张重打。中途失败不中断，返回逐张结果。</summary>
    public ReprintAllResult ReprintAllFailed(long operatorId)
    {
        var failed = _repos.PrintTickets.All()
            // 只捞真正需要补的：打失败的 + 已提交但没确认的
            .Where(t => t.Status is TicketStatus.Fail or TicketStatus.Unconfirmed)
            .OrderBy(t => t.Id)
            .ToList();

        var ok = 0;
        var failures = new List<string>();

        foreach (var ticket in failed)
        {
            try
            {
                var outcome = _printing.ReprintTicket(ticket.Id, operatorId);

                if (outcome.Ok)
                {
                    ok++;
                }
                else
                {
                    failures.Add($"{ticket.TicketNo}：{outcome.Message}");
                }
            }
            catch (Exception ex) when (ex is DomainException)
            {
                failures.Add($"{ticket.TicketNo}：{ex.Message}");
            }
        }

        return new ReprintAllResult(ok, failures.Count, failures);
    }

    /// <summary>
    /// 清理历史：只清**成功**且早于阈值的。
    /// </summary>
    /// <param name="olderThan">
    /// 只清这个时间之前的；为空用 <see cref="DefaultSuccessRetention"/>（7 天）。
    /// </param>
    /// <remarks>
    /// <para>
    /// 待打印 / 失败 / 已作废一律不动 —— 清掉待办等于把人要干的活扔了。
    /// </para>
    /// <para>
    /// <b>阈值不是可选项</b>：原来没有时间条件，界面对话框却写着"清理 7 天前已打印成功的记录"，
    /// 于是点一次会把**今天刚打完**的工单也删掉 —— 收银员想回查"中午那张单到底打没打"
    /// 已经查不到了，而且工单号按"当天条数+1"生成，删完还会撞号。
    /// </para>
    /// </remarks>
    public int ClearSuccess(TimeSpan? olderThan = null)
    {
        var deadline = AppTime.ToDbText(_now() - (olderThan ?? DefaultSuccessRetention));

        var victims = _repos.PrintTickets.All()
            .Where(t => t.Status == TicketStatus.Success)
            // 只清早于阈值的（库里时间是 yyyy-MM-dd HH:mm:ss 文本，字符串比较即可）
            .Where(t => string.CompareOrdinal(t.CreatedAt, deadline) < 0)
            .ToList();

        foreach (var ticket in victims)
        {
            _repos.PrintTickets.Delete(ticket.Id);
        }

        return victims.Count;
    }

    /// <summary>已打印成功的工单保留多久（再早的才允许清掉）</summary>
    public static readonly TimeSpan DefaultSuccessRetention = TimeSpan.FromDays(7);

    // ─────────────────────────── 内部 ───────────────────────────

    private PrintTicket Require(long ticketId) =>
        _repos.PrintTickets.GetByKey(ticketId)
        ?? throw new DomainNotFoundException($"打印工单 {ticketId} 不存在");

    /// <summary>
    /// 为什么这张不能重打；可以重打返回 null。
    /// </summary>
    /// <remarks>
    /// 判断本身在 <see cref="TicketReprintPolicy"/>（服务层也在用同一份）：
    /// 界面置灰只是提前提示，真正拦住越界的是服务层那一道。
    /// </remarks>
    private static string? ReprintBlockedReason(PrintTicket ticket) =>
        TicketReprintPolicy.BlockedReason(ticket);

    private PrintQueueRow ToRow(PrintTicket ticket)
    {
        var order = _repos.Orders.GetByKey(ticket.OrderId);

        return new PrintQueueRow(
            ticket.Id,
            ticket.CreatedAt,
            ticket.TicketNo,
            order?.OrderNo ?? $"#{ticket.OrderId}",
            TableNumber.Display(order?.TableNo),
            TypeTextOf(ticket.TicketType),
            ticket.PrinterName,
            ticket.ItemCount,
            ticket.Status,
            StatusTextOf(ticket.Status),
            ticket.ErrMsg,
            ReprintBlockedReason(ticket) is null,
            ticket.Status is TicketStatus.Fail or TicketStatus.Pending or TicketStatus.Unconfirmed,
            ReprintBlockedReason(ticket));
    }

    private bool Matches(PrintTicket ticket, string keyword)
    {
        var order = _repos.Orders.GetByKey(ticket.OrderId);

        return Contains(ticket.TicketNo, keyword)
            || Contains(order?.OrderNo, keyword)
            || Contains(order?.TableNo, keyword);
    }

    private static bool Contains(string? value, string keyword) =>
        value is not null && value.Contains(keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>状态中文（界面直接用，避免各处再写一套映射）</summary>
    public static string StatusTextOf(string status) => status switch
    {
        TicketStatus.Pending => "待打印",
        TicketStatus.Success => "已打印",
        TicketStatus.Unconfirmed => "已提交未确认",
        TicketStatus.Fail => "打印失败",
        TicketStatus.Voided => "不再打",
        _ => status
    };

    /// <summary>工单类型中文</summary>
    public static string TypeTextOf(string ticketType) => ticketType switch
    {
        ItemChangeType.Normal => "首单",
        ItemChangeType.Add => "加菜单",
        ItemChangeType.Void => "退菜单",
        _ => ticketType
    };

    /// <summary>
    /// 状态筛选的规范化：null / "" / "ALL" 表示不筛；未知值直接报错。
    /// </summary>
    /// <remarks>
    /// 不认识的筛选值若被悄悄忽略，界面会"筛了跟没筛一样"，而人以为筛过了。
    /// </remarks>
    private static string? NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status) || string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var known = new[]
        {
            TicketStatus.Pending, TicketStatus.Success, TicketStatus.Unconfirmed,
            TicketStatus.Fail, TicketStatus.Voided
        };

        var hit = known.FirstOrDefault(s => string.Equals(s, status, StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainValidationException($"不认识的状态筛选值：{status}");

        return hit;
    }

    /// <summary>日期窗口；起止反了自动对调（与订单查询同一约定）。</summary>
    private (string From, string To) Window(string? from, string? to)
    {
        var now = _now();
        var defaultFrom = now - DefaultWindow;

        var start = string.IsNullOrWhiteSpace(from)
            ? defaultFrom.Date
            : DateTime.Parse(from, System.Globalization.CultureInfo.InvariantCulture).Date;

        var end = string.IsNullOrWhiteSpace(to)
            ? now
            : DateTime.Parse(to, System.Globalization.CultureInfo.InvariantCulture).Date.AddDays(1).AddSeconds(-1);

        if (start > end)
        {
            (start, end) = (end.Date, start.Date.AddDays(1).AddSeconds(-1));
        }

        return (AppTime.ToDbText(start), AppTime.ToDbText(end));
    }
}

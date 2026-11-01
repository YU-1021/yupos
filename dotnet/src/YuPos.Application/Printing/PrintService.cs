using System.Text.Json;
using YuPos.Application.Orders;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Application.Printing;

/// <summary>一次打印的结果。</summary>
/// <param name="JobType">单据类型（receipt / kitchen）</param>
/// <param name="Dispatched">是否有内容被投递</param>
/// <param name="Message">给收银员看的说明</param>
/// <param name="TicketIds">新建的工单 id（厨房单才有）</param>
/// <param name="Files">模拟模式下写出的文件</param>
public sealed record PrintOutcome(
    string JobType,
    bool Dispatched,
    string Message,
    IReadOnlyList<long> TicketIds,
    IReadOnlyList<string> Files)
{
    public static PrintOutcome Nothing(string jobType, string message) =>
        new(jobType, false, message, [], []);
}

/// <summary>
/// 打印编排：渲染单据 → 投递 → 记工单与日志。
///
/// <para><b>两类纸，各走各的</b>：</para>
/// <list type="bullet">
///   <item><b>厨房单</b>（80mm，刀片机）：<b>一道菜一张纸</b>，每张末尾切一刀。
///     标题区分首菜单 / 加菜单 / 退菜单 —— 厨师靠它判断是正常做、插单还是停做。</item>
///   <item><b>消费小票</b>（58mm）：结算后自动打给顾客；收银页也能手动补打。</item>
/// </list>
///
/// <para>
/// <b>已经取消的东西</b>：给客人/前台看的「出菜单」「加菜单」。
/// 用户明确不需要，留着只是多一套要维护的模板。
/// </para>
///
/// <para><b>三条不能破的规矩</b>（都来自踩过的坑）：</para>
/// <list type="number">
///   <item><b>先投递，再标记"已派发"</b>。反过来一旦卡纸，这张单就永久消失了。</item>
///   <item><b>补打绝不改动业务数据</b>。不回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，
///     也不新建工单（新建会让"出过几次单"查不清）。</item>
///   <item><b>打印失败也要标记已派发</b>：否则收银员每点一次都会重打，
///     厨房被重复单轰炸。宁可漏一张让人工补。</item>
/// </list>
/// </summary>
public sealed class PrintService
{
    private const string JobReceipt = "receipt";
    private const string JobKitchen = "kitchen";

    private const string TicketStatusPending = "PENDING";
    private const string TicketStatusSuccess = "SUCCESS";
    private const string TicketStatusFail = "FAIL";

    private readonly Repositories _repos;
    private readonly OrderService _orders;
    private readonly PrintDispatcher _dispatcher;
    private readonly PrinterResolver _printers;
    private readonly AppSettings _settings;
    private readonly Func<DateTime> _now;

    public PrintService(
        Repositories repositories,
        OrderService orders,
        PrintDispatcher dispatcher,
        AppSettings settings,
        Func<DateTime>? now = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _now = now ?? (() => AppTime.Now);
        _printers = new PrinterResolver(repositories);
    }

    /// <summary>打印机解析（设置页与收银页展示用）</summary>
    public PrinterResolver Printers => _printers;

    // ─────────────────────────── 厨房单 ───────────────────────────

    /// <summary>
    /// 出单到厨房：把"尚未派发"的菜**一道一张**打出来。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 首单行打成「首菜单」，加菜行打成「加菜单」，各成一张纸。
    /// <b>同一道菜若同时出现在首菜单与加菜单里，会出两张纸</b>
    /// （用户明确要求区分：厨师可能首单那份已经做好了）。
    /// </para>
    /// <para>
    /// <b>每张纸各自是一个打印任务</b>（用户要求"把每一样菜分别放在不同的打印任务里"）：
    /// 80mm 机每完成一个任务切一刀，所以不需要我们在数据里写切线。
    /// 失败也不中断后面的菜 —— 一张纸没出来不该让其他菜也出不来。
    /// </para>
    /// </remarks>
    public PrintOutcome SendKitchen(long orderId, long operatorId)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        var plan = KitchenTicketPlanner.Plan(detail.Lines);
        if (plan.IsEmpty)
        {
            return PrintOutcome.Nothing(JobKitchen, "没有需要出单的菜（可能已经出过单了）");
        }

        var slips = BuildSlips(detail, plan);

        if (slips.Count == 0)
        {
            // 只有退菜待处理：退菜不出纸（店家自己去厨房把那张纸拿走），
            // 但仍要把这些行标记掉，否则"待出单"会一直挂着。
            _orders.MarkKitchenDispatched(orderId, plan.RowIds, null);
            return PrintOutcome.Nothing(JobKitchen, "只有退菜，不需要出纸（请到厨房把原来的单拿走）");
        }

        var printer = ResolveKitchenPrinter(plan);
        var cols = KitchenColumns(printer);

        var ticketId = CreateTicket(
            orderId,
            KindOf(plan),
            plan.RowIds,
            slips.Count,
            printer,
            cols,
            operatorId);

        // 一道菜一个打印任务：逐个投递，单个失败不影响其余的菜
        var files = new List<string>();
        var failures = new List<string>();

        foreach (var slip in slips)
        {
            var text = KitchenSlipTemplate.RenderText(slip, cols);
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, cols);

            // 标签带上"首菜单/加菜单"，诊断文件名就成了 kitchen-first-小炒肉 / kitchen-add-小炒肉。
            // 同一样菜在首菜单与加菜单里各一张时，光看文件名也能分清是哪一张
            var one = Dispatch(JobKitchen, printer, buffer, text, SlipLabel(slip), cols, files);

            if (!one.Ok)
            {
                failures.Add($"{slip.DishName}（{one.Message}）");
            }
        }

        var summary = failures.Count == 0
            ? new DispatchSummary(true, string.Empty)
            : new DispatchSummary(false, string.Join("；", failures));

        UpdateTicketStatus(ticketId, summary.Ok ? TicketStatusSuccess : TicketStatusFail, summary.Message);
        RecordLog(orderId, JobKitchen, printer, cols, slips.Count, summary, operatorId);

        // **投递之后**才标记已派发；打印失败也标记（见类注释里的取舍）
        _orders.MarkKitchenDispatched(orderId, plan.RowIds, ticketId);

        var kinds = string.Join("、", slips.Select(s => s.Kind).Distinct(StringComparer.Ordinal));

        return new PrintOutcome(
            JobKitchen,
            true,
            summary.Ok
                ? $"已出 {slips.Count} 张（{kinds}）到厨房"
                : $"已出 {slips.Count - failures.Count}/{slips.Count} 张（{kinds}），未送达：{summary.Message}",
            [ticketId],
            files);
    }

    /// <summary>
    /// 把出单计划摊成**一份菜一张纸**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>一份菜一张纸，且菜名带圈号</b>（用户 2026-11-01 第三次调整）。
    /// </para>
    /// <para>
    /// 先是"按菜名合并"，会把备注吃掉：一份少辣一份免葱合并成"x2份"之后
    /// "哪一份少辣"就丢了；于是改成逐份出纸；再往后点菜页也变成
    /// "点一次同一样菜就多一行"，那两边的编号必须能对上 ——
    /// 所以纸上直接印圈号（<c>小炒肉 ①</c>），与点菜页上那一份一一对应。
    /// </para>
    /// <para>
    /// <b>圈号按整单算，不是按这一批算</b>：小炒肉 ① 已经出过纸、
    /// 现在加一份，加菜单那张必须写 ② —— 若按本批算成 ①，
    /// 服务员拿着 ① 会跟已经在厨房的那张撞号。
    /// </para>
    /// <para>
    /// <b>退菜不出纸</b>：客人退掉的菜由店家自己到厨房把那张纸拿走 ——
    /// 纸已经在厨师手上了，再补一张"退菜单"反而容易和正常单混在一起。
    /// 所以退菜行只做留痕与账目，不进厨房单。
    /// </para>
    /// </remarks>
    private static List<KitchenSlip> BuildSlips(OrderDetail detail, KitchenTicketPlan plan)
    {
        var table = TableNumber.Display(detail.Order.TableNo);
        var slips = new List<KitchenSlip>(plan.Normal.Count + plan.Additions.Count);

        var (firstOrdinal, portionCount) = AnalysePortions(detail);

        // 一行 → 逐份摊开。一份一张，每张带自己的备注与圈号
        void Expand(string kind, OrderLine line)
        {
            var count = Math.Max(1, line.EffectiveQty);
            var start = firstOrdinal.GetValueOrDefault(line.Id, 1);
            var total = portionCount.GetValueOrDefault(line.DishName, 1);

            for (var i = 0L; i < count; i++)
            {
                slips.Add(new KitchenSlip(
                    kind,
                    table,
                    line.DishName,
                    // 这道菜整单只有一份时不编号：孤零零一个 ① 只是噪音，
                    // 还容易让人以为 ② 没打出来
                    PortionLabel: total > 1 ? PortionNumber.Circled(start + i) : null,
                    line.Remark));
            }
        }

        // 顺序按"首单 → 加菜"：厨师先做正菜，再看插单
        foreach (var line in plan.Normal)
        {
            Expand(KitchenSlipKind.First, line);
        }

        foreach (var line in plan.Additions)
        {
            Expand(KitchenSlipKind.Added, line);
        }

        // 退菜行**不出纸**：店家自己到厨房把那张纸拿走（见方法注释）
        return slips;
    }

    /// <summary>
    /// 厨房单的文件/任务标签：<c>first-小炒肉</c> / <c>add-小炒肉</c>。
    /// </summary>
    /// <remarks>
    /// 用户要求"文件命名 kitchen 后面加上 add 方便诊断"。
    /// 同一样菜在首菜单与加菜单里会各出一张，光靠菜名分不清是哪一张，
    /// 所以把标题也编进标签里。
    /// </remarks>
    private static string SlipLabel(KitchenSlip slip) =>
        slip.Kind == KitchenSlipKind.Added ? $"add-{slip.DishName}" : $"first-{slip.DishName}";
    /// <summary>
    /// 算出每道菜在整单里的份数与每一行的起始圈号。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>按整单算，不按这一批算</b>：小炒肉 ① 已经出过纸、现在加一份，
    /// 加菜单那张必须写 ② —— 按本批算成 ① 会跟已经在厨房的那张撞号，
    /// 服务员没法对上。
    /// </para>
    /// <para>
    /// <b>编号要稳定</b>：统计范围是"所有非退菜行"，<b>不看某一份是否已被退掉</b>。
    /// 否则退掉 ① 之后 ② 会变成 ①，而服务员手里/厨房手上的纸还是旧号。
    /// </para>
    /// <para>
    /// 自定义临时菜不送厨房（由调用方过滤），这里只是照全体算顺序。
    /// </para>
    /// </remarks>
    private static (Dictionary<long, long> FirstOrdinal, Dictionary<string, long> PortionCount) AnalysePortions(
        OrderDetail detail)
    {
        var rows = detail.Lines.Lines
            .Where(l => !l.IsVoid)
            .OrderBy(l => l.SortKey)
            .ThenBy(l => l.Id)
            .ToArray();

        var portionCount = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in rows)
        {
            portionCount[line.DishName] =
                portionCount.GetValueOrDefault(line.DishName) + Math.Max(1, line.EffectiveQty);
        }

        var firstOrdinal = new Dictionary<long, long>();
        var seen = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var line in rows)
        {
            var next = seen.GetValueOrDefault(line.DishName) + 1;
            firstOrdinal[line.Id] = next;
            seen[line.DishName] = next + Math.Max(1, line.EffectiveQty) - 1;
        }

        return (firstOrdinal, portionCount);
    }

    /// <summary>整批工单的类型：混批时按"首单优先"记，仅用于回溯</summary>
    private static string KindOf(KitchenTicketPlan plan) =>
        plan.Normal.Count > 0 ? ItemChangeType.Normal
        : plan.Additions.Count > 0 ? ItemChangeType.Add
        : ItemChangeType.Void;

    /// <summary>80mm 是厨房机的默认纸宽；登记了打印机就按登记的来</summary>
    private static int KitchenColumns(Printer? printer) =>
        (int)(printer?.PaperCols ?? KitchenSlipTemplate.DefaultCols);

    private Printer? ResolveKitchenPrinter(KitchenTicketPlan plan)
    {
        // 同一批里可能有多个分类，用第一道菜的绑定做代表 ——
        // 一次投递只能进一台机器，按分类拆单属于后续增强
        var categoryId = plan.Normal.Concat(plan.Additions).Concat(plan.Voids)
            .Select(l => l.Item.CategoryId)
            .FirstOrDefault(id => id is not null);

        return _printers.Resolve(PrinterUsage.Kitchen, categoryId) ?? _printers.Kitchen();
    }

    // ─────────────────────────── 消费小票 ───────────────────────────

    /// <summary>
    /// 打消费小票。**只允许已结算的订单**（它是结算凭证，给顾客带走的）。
    /// </summary>
    public PrintOutcome PrintReceipt(long orderId, long operatorId)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        if (string.Equals(detail.Order.Status, OrderStatus.Pending, StringComparison.Ordinal) ||
            string.Equals(detail.Order.Status, OrderStatus.Cancelled, StringComparison.Ordinal))
        {
            throw new DomainStateException(
                $"订单当前是「{OrderStateMachine.TextOf(detail.Order.Status)}」，结算之后才能打消费小票");
        }

        var printer = _printers.Receipt();
        var cols = (int)(printer?.PaperCols ?? _settings.Receipt.PaperCols);

        var data = new ReceiptPrintData(
            ShopName: _settings.App.ShopName,
            ShopPhone: _settings.App.ShopPhone,
            PaperCols: cols,
            Order: detail.Order,
            Items: detail.Lines.Effective,
            PaidCent: detail.Order.PaidCent,
            Footer: _settings.Receipt.Footer);

        var text = ReceiptTemplate.RenderText(data);
        var buffer = ReceiptTemplate.BuildBuffer(data);

        var files = new List<string>();
        var summary = Dispatch(JobReceipt, printer, buffer, text, null, cols, files);
        RecordLog(orderId, JobReceipt, printer, cols, detail.Lines.Effective.Count, summary, operatorId);

        return new PrintOutcome(
            JobReceipt,
            true,
            summary.Ok ? "已打消费小票" : $"小票未送达：{summary.Message}",
            [],
            files);
    }

    // ─────────────────────────── 补打 ───────────────────────────

    /// <summary>
    /// 补打一张厨房工单。
    /// </summary>
    /// <remarks>
    /// <b>绝不改动业务数据</b>：只按工单里记的明细行重建那几张纸并投递，
    /// 不回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，也不新建工单。
    /// </remarks>
    public PrintOutcome ReprintTicket(long ticketId, long operatorId)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 不存在");

        var detail = _orders.GetDetail(ticket.OrderId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 对应的订单不存在");

        var rowIds = ParseTicketRows(ticket.ItemsJson);
        var rows = detail.Lines.Lines.Where(l => rowIds.Contains(l.Id)).ToArray();

        if (rows.Length == 0)
        {
            return PrintOutcome.Nothing(JobKitchen, "这张工单的明细已不在订单里，无法补打");
        }

        var table = TableNumber.Display(detail.Order.TableNo);

        // 与原单同样的规矩：逐份出纸、带备注与圈号（圈号按整单算，补打才不会错号）
        var slips = new List<KitchenSlip>();
        var (firstOrdinal, portionCount) = AnalysePortions(detail);

        foreach (var l in rows)
        {
            var kind = KitchenSlipKind.Of(l.ChangeType);
            var count = Math.Max(1, l.ChangeType == ItemChangeType.Void ? l.Item.ChangeQty : l.EffectiveQty);
            var start = firstOrdinal.GetValueOrDefault(l.Id, 1);
            var total = portionCount.GetValueOrDefault(l.DishName, 1);

            for (var i = 0L; i < count; i++)
            {
                slips.Add(new KitchenSlip(
                    kind,
                    table,
                    l.DishName,
                    PortionLabel: total > 1 ? PortionNumber.Circled(start + i) : null,
                    l.Remark));
            }
        }

        var printer = _printers.Kitchen();
        var cols = (int)(ticket.PaperCols ?? KitchenColumns(printer));

        var files = new List<string>();
        var failures = new List<string>();

        foreach (var slip in slips)
        {
            var text = KitchenSlipTemplate.RenderText(slip, cols);
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, cols);
            var one = Dispatch(JobKitchen, printer, buffer, text, $"补打 {ticket.TicketNo}", cols, files);

            if (!one.Ok)
            {
                failures.Add($"{slip.DishName}（{one.Message}）");
            }
        }

        var summary = failures.Count == 0
            ? new DispatchSummary(true, string.Empty)
            : new DispatchSummary(false, string.Join("；", failures));

        RecordLog(ticket.OrderId, JobKitchen, printer, cols, slips.Count, summary, operatorId);

        return new PrintOutcome(
            JobKitchen,
            true,
            summary.Ok
                ? $"已补打工单 {ticket.TicketNo}（{slips.Count} 张）"
                : $"补打 {ticket.TicketNo} 有 {failures.Count} 张未送达：{summary.Message}",
            [ticketId],
            files);
    }

    /// <summary>工单里记的明细行 id（JSON 数组）</summary>
    private static IReadOnlyList<long> ParseTicketRows(string? itemsJson)
    {
        if (string.IsNullOrWhiteSpace(itemsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<long[]>(itemsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>建一张工单记录（先记 PENDING，投递后改状态）</summary>
    private long CreateTicket(
        long orderId,
        string ticketType,
        IReadOnlyList<long> rowIds,
        int slipCount,
        Printer? printer,
        int cols,
        long operatorId)
    {
        var ticket = new PrintTicket
        {
            OrderId = orderId,
            TicketNo = NextTicketNo(),
            TicketType = ticketType,
            PrinterId = printer?.Id,
            PrinterName = printer?.Name,
            PaperCols = cols,
            // 张数 = 纸的张数（一道菜一张），不是明细行数
            ItemCount = slipCount,
            ItemsJson = JsonSerializer.Serialize(rowIds),
            PrintMode = TicketPrintMode.Manual,
            Status = TicketStatusPending,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        };

        return _repos.PrintTickets.Insert(ticket);
    }

    /// <summary>
    /// 工单号：<c>K</c> + yyyyMMdd + 当天 4 位序号。
    /// </summary>
    /// <remarks>
    /// 工单号只是给人回查用的，不是账目凭据；真正的凭据是单号 <c>order_no</c>。
    /// </remarks>
    private string NextTicketNo()
    {
        var date = AppTime.ToCompactDate(_now());
        var prefix = $"K{date}";
        var count = _repos.PrintTickets.All()
            .Count(t => t.TicketNo.StartsWith(prefix, StringComparison.Ordinal));

        return $"{prefix}{(count + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>投递，并把结果归一成"成功/失败 + 说明"</summary>
    private DispatchSummary Dispatch(
        string jobType,
        Printer? printer,
        byte[] buffer,
        string text,
        string? label,
        int cols,
        List<string> files)
    {
        try
        {
            var result = _dispatcher.Dispatch(printer?.Name, buffer, text, jobType, label, cols);

            if (result.FilePath is not null)
            {
                files.Add(result.FilePath);
            }

            return new DispatchSummary(result.Printed, result.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // 打印失败不能让整笔业务失败：单已经开了、钱已经收了，
            // 纸没出来是"少一张纸"，不该把已完成的收款回滚
            return new DispatchSummary(false, ex.Message);
        }
    }

    private void UpdateTicketStatus(long ticketId, string status, string? message)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId);
        if (ticket is null)
        {
            return;
        }

        ticket.Status = status;
        ticket.ErrMsg = status == TicketStatusSuccess ? null : message;
        _repos.PrintTickets.Update(ticket, ticketId);
    }

    private void RecordLog(
        long orderId,
        string jobType,
        Printer? printer,
        int cols,
        int itemCount,
        DispatchSummary summary,
        long operatorId)
    {
        _repos.PrintLogs.Insert(new PrintLog
        {
            OrderId = orderId,
            JobType = jobType,
            PrinterId = printer?.Id,
            PrinterName = printer?.Name,
            PaperCols = cols,
            ItemCount = itemCount,
            Status = summary.Ok ? TicketStatusSuccess : TicketStatusFail,
            ErrMsg = summary.Ok ? null : summary.Message,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        });
    }

    private readonly record struct DispatchSummary(bool Ok, string Message);
}

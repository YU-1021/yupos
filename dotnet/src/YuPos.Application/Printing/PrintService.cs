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
/// <param name="JobType">单据类型（receipt / slip / kitchen）</param>
/// <param name="Dispatched">是否有内容被投递</param>
/// <param name="Message">给收银员看的说明</param>
/// <param name="TicketIds">新建的工单 id（厨房单才会有）</param>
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
/// <para>
/// <b>两条不能破的规矩</b>（都来自旧版踩过的坑）：
/// </para>
/// <list type="number">
///   <item><b>先投递，再标记"已派发"</b>。反过来一旦打印机卡纸，
///     这张单就永久消失了（系统认为已出、实际没出）。</item>
///   <item><b>补打绝不改动业务数据</b>。补打只是"再印一份纸"，
///     不能回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，
///     否则补打会被当成"又出了一次单"，厨房多收一张、账目也会乱。</item>
/// </list>
///
/// <para>
/// <b>打印失败也要标记已派发</b>：否则收银员每点一次"出单"都会重打一遍，
/// 厨房会收到好几张同样的单。宁可漏一张让人工补，也不要重复轰炸厨房 ——
/// 这个取舍是刻意的，与旧版一致。
/// </para>
/// </summary>
public sealed class PrintService
{
    private const string JobReceipt = "receipt";
    private const string JobSlip = "slip";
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
    /// 出单到厨房：把"尚未派发"的首单/加菜/退菜分别打成工单。
    /// </summary>
    /// <remarks>
    /// 三类内容各打一张而不是混在一张：厨房按单做菜，
    /// "客人退了什么"和"客人加了什么"混在一起最容易看漏。
    /// </remarks>
    public PrintOutcome SendKitchen(long orderId, long operatorId)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        var plan = KitchenTicketPlanner.Plan(detail.Lines);
        if (plan.IsEmpty)
        {
            return PrintOutcome.Nothing(JobKitchen, "没有需要出单的菜（可能已经出过单）");
        }

        var allRowIds = plan.RowIds;
        var ticketIds = new List<long>();
        var files = new List<string>();
        var failures = new List<string>();

        // 三类各一张单；用同一个工单号的序号段，便于按订单回查
        foreach (var (type, lines) in new[]
                 {
                     (ItemChangeType.Normal, plan.Normal),
                     (ItemChangeType.Add, plan.Additions),
                     (ItemChangeType.Void, plan.Voids)
                 })
        {
            if (lines.Count == 0)
            {
                continue;
            }

            var printer = ResolveKitchenPrinter(lines);
            var ticket = CreateTicket(orderId, type, lines, printer, operatorId);

            var result = RenderAndDispatch(
                ticket,
                type,
                lines,
                detail.Order,
                printer,
                operatorId,
                files,
                failures);

            ticketIds.Add(ticket);
            _ = result;
        }

        // **投递之后**才标记已派发；打印失败也标记（见类注释里的取舍）
        _orders.MarkKitchenDispatched(orderId, allRowIds, ticketIds.Count > 0 ? ticketIds[0] : null);

        var message = failures.Count == 0
            ? $"已出单 {ticketIds.Count} 张到厨房"
            : $"已出单 {ticketIds.Count} 张，但有 {failures.Count} 张未送达：{string.Join("；", failures)}";

        return new PrintOutcome(JobKitchen, true, message, ticketIds, files);
    }

    /// <summary>按菜品所属分类挑出品口；没配置分类绑定时用默认厨房机</summary>
    private Printer? ResolveKitchenPrinter(IReadOnlyList<OrderLine> lines)
    {
        // 同一张单里可能有多个分类，用第一道菜的绑定做代表 ——
        // 一张纸只能进一台机器，混分类的分单属于后续增强（见计划文档）
        var categoryId = lines
            .Select(l => l.Item.CategoryId)
            .FirstOrDefault(id => id is not null);

        return _printers.Resolve(PrinterUsage.Kitchen, categoryId) ?? _printers.Kitchen();
    }

    // ─────────────────────────── 顾客小票 ───────────────────────────

    /// <summary>
    /// 打顾客小票。**只允许已支付的订单**（它是结算凭证，给顾客带走的）。
    /// </summary>
    /// <param name="orderId">订单</param>
    /// <param name="operatorId">经手人</param>
    /// <param name="reprint">是否补打（会多一行标记）</param>
    public PrintOutcome PrintReceipt(long orderId, long operatorId, bool reprint = false)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        if (!string.Equals(detail.Order.Status, OrderStatus.Paid, StringComparison.Ordinal) &&
            !string.Equals(detail.Order.Status, OrderStatus.Making, StringComparison.Ordinal) &&
            !string.Equals(detail.Order.Status, OrderStatus.Done, StringComparison.Ordinal))
        {
            throw new DomainStateException(
                $"订单当前是「{OrderStateMachine.TextOf(detail.Order.Status)}」，结算之后才能打顾客小票");
        }

        var printer = _printers.Receipt();
        var cols = (int)(printer?.PaperCols ?? _settings.Receipt.PaperCols);

        var data = new ReceiptPrintData(
            ShopName: _settings.App.ShopName,
            ShopPhone: _settings.App.ShopPhone,
            Title: _settings.Receipt.Title,
            Footer: _settings.Receipt.Footer,
            PaperCols: cols,
            Reprint: reprint,
            Order: detail.Order,
            Items: detail.Lines.Effective,
            Payments: _repos.PayTransactions.All().Where(t => t.OrderId == orderId).ToArray());

        var text = ReceiptTemplate.RenderText(data);
        var buffer = ReceiptTemplate.BuildBuffer(data, (int)(printer?.CutMode ?? 0));

        var files = new List<string>();
        var outcome = Dispatch(
            JobReceipt,
            printer,
            buffer,
            text,
            reprint ? "补打小票" : null,
            cols,
            files);

        RecordLog(orderId, JobReceipt, printer, cols, detail.Lines.Effective.Count, outcome, operatorId);

        return new PrintOutcome(
            JobReceipt,
            true,
            reprint ? "已补打顾客小票" : "已打顾客小票",
            [],
            files);
    }

    // ─────────────────────────── 出菜单 / 加菜单 ───────────────────────────

    /// <summary>
    /// 打出菜单 / 加菜单（不含价格，给服务员核对与划菜）。
    /// </summary>
    /// <param name="orderId">订单</param>
    /// <param name="operatorId">经手人</param>
    /// <param name="slipType">ORDER 出菜单 / ADD 加菜单</param>
    public PrintOutcome PrintOrderSlip(long orderId, long operatorId, string slipType)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        var isAdd = string.Equals(slipType, SlipType.Add, StringComparison.Ordinal);

        // 出菜单：整单当前有效的菜（含不送厨房的酒水、纸巾）
        // 加菜单：本次新增的菜
        var source = isAdd
            ? detail.Lines.Additions.Where(l => l.EffectiveQty > 0).ToArray()
            : detail.Lines.Effective.Where(l => l.EffectiveQty > 0).ToArray();

        if (source.Length == 0)
        {
            return PrintOutcome.Nothing(JobSlip, isAdd ? "本次没有加菜" : "订单里没有菜品");
        }

        var lines = source
            .Select(l => new OrderSlipLine(
                l.DishName,
                l.EffectiveQty,
                l.Remark,
                l.CategoryName,
                isAdd || l.ChangeType == ItemChangeType.Add))
            .ToArray();

        var printer = _printers.Receipt();
        var cols = (int)(printer?.PaperCols ?? _settings.Receipt.PaperCols);

        var data = new OrderSlipPrintData(
            ShopName: _settings.App.ShopName,
            Order: detail.Order,
            Items: lines,
            SlipType: isAdd ? SlipType.Add : SlipType.Order,
            CategoryOrder: CategoryOrderMap(),
            Cols: cols,
            PrintTime: AppTime.ToDbText(_now()),
            PrintRemark: true);

        var text = OrderSlipTemplate.RenderText(data);
        var buffer = OrderSlipTemplate.BuildBuffer(data, (int)(printer?.CutMode ?? 0));

        var files = new List<string>();
        var outcome = Dispatch(JobSlip, printer, buffer, text, null, cols, files);
        RecordLog(orderId, JobSlip, printer, cols, lines.Length, outcome, operatorId);

        return new PrintOutcome(
            JobSlip,
            true,
            isAdd ? "已打加菜单" : "已打出菜单",
            [],
            files);
    }

    /// <summary>分类排序表（出菜单按它分组）</summary>
    private Dictionary<string, int> CategoryOrderMap()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var category in _repos.Categories.All())
        {
            map[category.Name] = (int)category.SortNo;
        }

        return map;
    }

    // ─────────────────────────── 补打 ───────────────────────────

    /// <summary>
    /// 补打一张已存在的工单。
    /// </summary>
    /// <remarks>
    /// <b>绝不改动业务数据</b>：只重建字节并投递，
    /// 不回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，也不新建工单
    /// （新建会让"出过几次单"这件事查不清）。
    /// </remarks>
    public PrintOutcome ReprintTicket(long ticketId, long operatorId)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 不存在");

        var detail = _orders.GetDetail(ticket.OrderId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 对应的订单不存在");

        var rows = ParseTicketRows(ticket.ItemsJson, detail.Lines);
        var lines = rows.Select(id => detail.Lines.Lines.FirstOrDefault(l => l.Id == id))
            .Where(l => l is not null)
            .Select(l => l!)
            .ToArray();

        if (lines.Length == 0)
        {
            return PrintOutcome.Nothing(JobKitchen, "这张工单的明细已不在订单里，无法补打");
        }

        var printer = _printers.Kitchen();
        var cols = (int)(ticket.PaperCols ?? printer?.PaperCols ?? _settings.Kitchen.PaperCols);

        var data = new KitchenPrintData(
            ShopName: _settings.App.ShopName,
            Order: detail.Order,
            PrinterName: printer?.Name,
            Section: new KitchenSection(
                ticket.TicketType,
                lines.Select(l => new KitchenLine(l.DishName, l.EffectiveQty, l.Remark, l.PriceCent)).ToArray()),
            Cols: cols,
            PrintTime: AppTime.ToDbText(_now()),
            PrintRemark: _settings.Kitchen.PrintRemark);

        var text = KitchenTemplate.RenderText(data);
        var buffer = KitchenTemplate.BuildBuffer(data, (int)(printer?.CutMode ?? 0));

        var files = new List<string>();
        var outcome = Dispatch(JobKitchen, printer, buffer, text, $"补打 {ticket.TicketNo}", cols, files);
        RecordLog(ticket.OrderId, JobKitchen, printer, cols, lines.Length, outcome, operatorId, ticketId);

        return new PrintOutcome(JobKitchen, true, $"已补打工单 {ticket.TicketNo}", [ticketId], files);
    }

    /// <summary>工单里记的明细行 id（JSON 数组）</summary>
    private static IReadOnlyList<long> ParseTicketRows(string? itemsJson, OrderLineSet lines)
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
            // 老工单的 JSON 形状可能不同；退化成"整单明细"也比补打失败好
            return lines.Lines.Select(l => l.Id).ToArray();
        }
    }

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>建一张工单记录（先记为 PENDING，投递后改状态）</summary>
    private long CreateTicket(
        long orderId,
        string ticketType,
        IReadOnlyList<OrderLine> lines,
        Printer? printer,
        long operatorId)
    {
        var ticket = new PrintTicket
        {
            OrderId = orderId,
            TicketNo = NextTicketNo(),
            TicketType = ticketType,
            PrinterId = printer?.Id,
            PrinterName = printer?.Name,
            PaperCols = printer?.PaperCols ?? _settings.Kitchen.PaperCols,
            ItemCount = lines.Count,
            ItemsJson = JsonSerializer.Serialize(lines.Select(l => l.Id).ToArray()),
            PrintMode = TicketPrintMode.Auto,
            Status = TicketStatusPending,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        };

        return _repos.PrintTickets.Insert(ticket);
    }

    /// <summary>
    /// 工单号：<c>K</c> + yyyyMMdd + 当天 4 位序号（与旧版一致）。
    /// </summary>
    /// <remarks>
    /// 用"当天已有工单数 + 1"而不是独立序号表：工单号只是给人回查用的，
    /// 不是账目凭据；而 <c>print_ticket</c> 没有唯一约束，
    /// 并发时偶尔重号也不会破坏数据（真正的凭据是单号 <c>order_no</c>）。
    /// </remarks>
    private string NextTicketNo()
    {
        var date = AppTime.ToCompactDate(_now());
        var prefix = $"K{date}";
        var count = _repos.PrintTickets.All()
            .Count(t => t.TicketNo.StartsWith(prefix, StringComparison.Ordinal));

        return $"{prefix}{(count + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    private DispatchSummary RenderAndDispatch(
        long ticketId,
        string ticketType,
        IReadOnlyList<OrderLine> lines,
        Order order,
        Printer? printer,
        long operatorId,
        List<string> files,
        List<string> failures)
    {
        var cols = (int)(printer?.PaperCols ?? _settings.Kitchen.PaperCols);

        var data = new KitchenPrintData(
            ShopName: _settings.App.ShopName,
            Order: order,
            PrinterName: printer?.Name,
            Section: new KitchenSection(
                ticketType,
                lines.Select(l => new KitchenLine(l.DishName, l.EffectiveQty, l.Remark, l.PriceCent)).ToArray()),
            Cols: cols,
            PrintTime: AppTime.ToDbText(_now()),
            PrintRemark: _settings.Kitchen.PrintRemark);

        var text = KitchenTemplate.RenderText(data);
        var buffer = KitchenTemplate.BuildBuffer(data, (int)(printer?.CutMode ?? 0));

        var before = files.Count;
        var summary = Dispatch(JobKitchen, printer, buffer, text, null, cols, files);
        _ = before;

        if (!summary.Ok)
        {
            failures.Add(summary.Message);
        }

        UpdateTicketStatus(ticketId, summary.Ok ? TicketStatusSuccess : TicketStatusFail, summary.Message);
        RecordLog(order.Id, JobKitchen, printer, cols, lines.Count, summary, operatorId, ticketId);

        return summary;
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
        long operatorId,
        long? ticketId = null)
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

        _ = ticketId;
    }

    private readonly record struct DispatchSummary(bool Ok, string Message);
}

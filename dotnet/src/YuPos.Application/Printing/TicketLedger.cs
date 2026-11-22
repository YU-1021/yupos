using System.Text.Json;
using YuPos.Application.Common;
using YuPos.Application.Orders;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Application.Printing;

/// <summary>
/// 打印服务的**工单簿记与打印日志**（<see cref="PrintService"/> 的分部文件）。
/// </summary>
/// <remarks>
/// <para>
/// 三件事：建工单、给工单定状态、写一行 <c>print_log</c>。
/// 加上"工单内容的落库格式"（<see cref="TicketContent"/>）与两个解析器。
/// </para>
/// <para>
/// <b>为什么把落库格式和解析放在一起</b>：这两件事必须一起改。
/// 格式改了解析没跟上，补打就会静默少行 —— 而补打少的行没人会发现，
/// 直到厨师说"这桌的鱼没单"。放在同一个文件里，改一处就会看见另一处。
/// </para>
/// </remarks>
public sealed partial class PrintService
{
    /// <summary>解析工单里的作业号（逗号分隔）；坏数据当作没有</summary>
    private static List<uint> ParseJobIds(string? jobIds)
    {
        if (string.IsNullOrWhiteSpace(jobIds))
        {
            return [];
        }

        var result = new List<uint>();

        foreach (var part in jobIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (uint.TryParse(part, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) &&
                id > 0)
            {
                result.Add(id);
            }
        }

        return result;
    }

    /// <summary>工单里记的明细行 id（旧格式：JSON 数组）</summary>
    private static IReadOnlyList<long> ParseTicketRows(string? itemsJson) =>
        ParseTicketContent(itemsJson).Rows;

    /// <summary>
    /// 把工单内容解析出来（新格式是快照 + 行 id，旧格式是行 id 数组）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要存快照</b>：原来只存明细行 id，补打时按 id 现查订单明细。
    /// 而"撤销退菜"是<b>物理删行</b>再重算 —— 删完之后那张工单按 id 一行也查不到，
    /// 补出来的纸就静默少了那几行，收银员与厨师都不会知道少了什么。
    /// </para>
    /// <para>
    /// <b>旧数据必须认得</b>：现场库里已经有"行 id 数组"格式的工单，
    /// 解析不出来就等于那些单永远补不了。所以顶层是数组时按老格式读（只有 Rows）。
    /// </para>
    /// </remarks>
    private static TicketContent ParseTicketContent(string? itemsJson)
    {
        if (string.IsNullOrWhiteSpace(itemsJson))
        {
            return TicketContent.Empty;
        }

        var text = itemsJson.TrimStart();

        try
        {
            // 旧格式：纯数组（只有行 id）
            if (text.StartsWith('['))
            {
                return new TicketContent([], JsonSerializer.Deserialize<long[]>(text) ?? []);
            }

            return JsonSerializer.Deserialize<TicketContent>(text) ?? TicketContent.Empty;
        }
        catch (JsonException)
        {
            return TicketContent.Empty;
        }
    }

    /// <summary>旧工单（没有快照）的补打内容：按行 id 现查明细并合并</summary>
    private static List<KitchenSlip> BuildSlipsFromRows(
        OrderDetail detail,
        IReadOnlyList<long> rowIds,
        string table)
    {
        if (rowIds.Count == 0)
        {
            return [];
        }

        var rows = detail.Lines.Lines.Where(l => rowIds.Contains(l.Id)).ToArray();

        // 与原单同样的规矩：按（标题 + 菜名）合并，同一样菜的数量合成一行
        var slips = new List<KitchenSlip>();
        var mergedAt = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var l in rows)
        {
            var kind = KitchenSlipKind.Of(l.ChangeType);
            var qty = Math.Max(1, l.ChangeType == ItemChangeType.Void ? l.Item.ChangeQty : l.EffectiveQty);
            var key = $"{kind}\u0000{l.DishName}";

            if (mergedAt.TryGetValue(key, out var at))
            {
                slips[at] = slips[at] with
                {
                    Qty = slips[at].Qty + qty,
                    Remark = string.IsNullOrWhiteSpace(slips[at].Remark) ? l.Remark : slips[at].Remark
                };
                continue;
            }

            mergedAt[key] = slips.Count;
            slips.Add(new KitchenSlip(kind, table, l.DishName, qty, l.Unit, l.Remark));
        }

        return slips;
    }

    /// <summary>把一张永远补不出来的工单标成"不再打"，并留下原因</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "标记失败只影响这张工单的后续提示，不能让补打流程抛异常。")]
    private void MarkUnprintable(PrintTicket ticket, string reason)
    {
        try
        {
            var row = _repos.PrintTickets.GetByKey(ticket.Id);

            if (row is null)
            {
                return;
            }

            row.Status = TicketStatus.Voided;
            row.ErrMsg = reason;
            _repos.PrintTickets.Update(row, ticket.Id);
        }
        catch (Exception ex)
        {
            _sink.Report(
                Steps.PrintReprint,
                StepVerdict.Degraded,
                $"工单 {ticket.Id} 无法补打，但「不再打」的标记没写进去（{ex.Message}）",
                ticket.OrderId,
                null,
                reason,
                _now);
        }
    }

    /// <summary>工单内容（落库格式）</summary>
    /// <param name="Slips">出纸内容快照 —— 明细被删之后靠它补打</param>
    /// <param name="Rows">明细行 id（回写归属用；旧格式只有这一项）</param>
    private sealed record TicketContent(IReadOnlyList<KitchenSlip> Slips, IReadOnlyList<long> Rows)
    {
        public static TicketContent Empty { get; } = new([], []);
    }

    /// <summary>建一张工单记录（先记 PENDING，投递后改状态）</summary>
    /// <remarks>
    /// <c>printMode</c> 记的是这张工单怎么来的：<c>AUTO</c> 出单自动打、
    /// <c>MANUAL</c> 手动打、<c>REPRINT</c> 补打。
    /// <b>必须区分开</b> —— 回查"这张纸到底是自动出的还是人补的"全靠它。
    /// </remarks>
    private long CreateTicket(
        long orderId,
        string ticketType,
        IReadOnlyList<long> rowIds,
        IReadOnlyList<KitchenSlip> slips,
        int slipCount,
        Printer? printer,
        int cols,
        long operatorId,
        string printMode)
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
            // **存内容快照**（不只是行 id）：撤销退菜是物理删行，
            // 只按 id 现查会让事后补打静默少行
            ItemsJson = JsonSerializer.Serialize(new TicketContent(slips, rowIds)),
            PrintMode = printMode,
            Status = TicketStatusPending,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        };

        return _repos.PrintTickets.Insert(ticket);
    }

    /// <summary>
    /// 工单号：<c>K</c> + yyyyMMdd + 当天序号。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 序号的来源是"当天已有号的最大值 + 1"，**不是"当天条数 + 1"**。
    /// 用条数的后果：清理掉几条成功记录、或进程重启（工单是内存队列）之后，
    /// 编号会退回去与已经打出去的工单重号 —— 而工单号正是人回查"这张纸打过没有"的依据。
    /// </para>
    /// <para>工单号只是给人回查用的，不是账目凭据；真正的凭据是单号 <c>order_no</c>。</para>
    /// </remarks>
    private string NextTicketNo()
    {
        var date = AppTime.ToCompactDate(_now());
        var prefix = $"K{date}";

        var max = 0;

        foreach (var ticket in _repos.PrintTickets.All())
        {
            if (!ticket.TicketNo.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(
                    ticket.TicketNo[prefix.Length..],
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var seq) &&
                seq > max)
            {
                max = seq;
            }
        }

        return $"{prefix}{(max + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>更新工单状态，并（可选）记下这一批的打印作业号。</summary>
    /// <remarks>
    /// 作业号只在"已提交未确认/失败"时有意义：它们是事后复核的唯一线索。
    /// 已确认出纸的工单不需要复核，但一起记下来也无害（复核时按状态跳过）。
    /// </remarks>
    private void UpdateTicketStatus(
        long ticketId,
        string status,
        string? message,
        IReadOnlyList<uint>? jobIds = null)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId);
        if (ticket is null)
        {
            return;
        }

        ticket.Status = status;
        ticket.ErrMsg = status == TicketStatusSuccess ? null : message;

        if (jobIds is { Count: > 0 })
        {
            ticket.JobIds = string.Join(',', jobIds);
        }

        _repos.PrintTickets.Update(ticket, ticketId);
    }

    /// <summary>
    /// 写一行打印日志（**旁路**）—— 失败只上报，绝不打断出单。
    /// </summary>
    /// <remarks>
    /// 日志没写进去的后果只是"少一条记录"；让它抛出去则会把已经打出来的纸
    /// 变成"没标已派发"，下次出单重复出纸 —— 两害相权，这才是更大的那个。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打印日志是旁路：写不进去只能上报，不能让一次已完成的出单失败。")]
    private void TryRecordLog(
        long orderId,
        string jobType,
        Printer? printer,
        int cols,
        int itemCount,
        PrintVerdict verdict,
        string message,
        long operatorId)
    {
        try
        {
            RecordLog(orderId, jobType, printer, cols, itemCount, verdict, message, operatorId);
        }
        catch (Exception ex)
        {
            _sink.Report(
                jobType == JobReceipt ? Steps.PrintReceipt : Steps.PrintKitchen,
                StepVerdict.Degraded,
                $"纸已投递，但打印日志没写进去（{ex.Message}）",
                orderId,
                null,
                ex.GetType().Name,
                _now);
        }
    }

    private void RecordLog(
        long orderId,
        string jobType,
        Printer? printer,
        int cols,
        int itemCount,
        PrintVerdict verdict,
        string message,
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

            // 日志状态只有 SUCCESS / FAIL 两档：print_log 的 status 列带
            // CHECK(status IN ('SUCCESS','FAIL')) 约束（v3 表结构不许在这里漂移）。
            // "已提交未确认"一律记 FAIL —— 它确实不是成功；具体差在哪写在 ErrMsg 里。
            Status = verdict == PrintVerdict.AllDelivered ? TicketStatusSuccess : TicketStatusFail,
            ErrMsg = verdict == PrintVerdict.AllDelivered ? null : message,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        });
    }
}

using YuPos.Application.Common;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Application.Printing;

/// <summary>
/// 打印服务的**与打印后台对表**（<see cref="PrintService"/> 的分部文件）。
/// </summary>
/// <remarks>
/// <para>
/// 解决的是实机上最气人的那类问题（店主 2026-11-22 反馈）：
/// 投递请求出去了、打印机还没响，程序就判成"失败"；过一会儿纸真的出来了，
/// 那条失败提示却一直挂着 —— 因为程序从来没回头再看一眼。
/// </para>
/// <para>
/// 这里只做两件事：<b>查</b>（问 Windows 打印后台这个作业还在不在、有没有错误位）
/// 和<b>改状态</b>（离队 → 成功）。<b>不补纸、不投递</b> ——
/// 店主定稿"机器不许偷偷重打"。
/// </para>
/// </remarks>
public sealed partial class PrintService
{
    /// <summary>
    /// 顺手核对一次打印后台；任何异常都吞掉。
    /// </summary>
    /// <remarks>
    /// 核对是旁路：查不动（权限/RPC）或本机没打印机时，绝不能让一次已经完成的出单失败。
    /// 真正的"要不要继续查"由界面上的计时器决定，这里只是尽量早地清掉"未确认"。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打印后台核对是旁路动作：失败只能下次再查，不能让已完成的出单失败。")]
    private void SyncQuietly()
    {
        try
        {
            SyncSpoolerStatuses();
        }
        catch (Exception)
        {
            // 见注释
        }
    }

    /// <summary>
    /// 与 Windows 打印后台核对"已提交未确认"的工单 —— 纸出来了就把状态改成成功。
    /// </summary>
    /// <param name="since">只核对这个时间之后创建的工单（默认 24 小时）</param>
    /// <remarks>
    /// <para>
    /// <b>解决的是真实现场问题</b>（店主 2026-11-22）：打印机预热慢，投递后 3 秒内
    /// 作业还在队列里，程序只能报"已提交未确认"，界面就显示成失败；
    /// 过一会儿纸出来了，可那个失败提示一直挂着 —— 因为程序从来没回头再看一眼。
    /// </para>
    /// <para>
    /// <b>判定交给纯函数</b>（<see cref="SpoolJobProbe.Recheck"/>）：
    /// 作业离队 → 打出来了；还在队列 → 继续等；带错误位 → 真失败；
    /// <b>查不动（权限/RPC）→ 什么都不改</b>，绝不能把"查不动"当成"打完了"。
    /// </para>
    /// <para>
    /// <b>不补纸、只改状态</b>：店主定稿"机器不许偷偷重打"，这里只把已经出来的纸
    /// 记成成功，不投递任何东西。
    /// </para>
    /// <para>
    /// 幂等：成功的工单不再查；没有作业号的（模拟打印 / 关掉送达确认）跳过。
    /// </para>
    /// </remarks>
    public SpoolSyncResult SyncSpoolerStatuses(TimeSpan? since = null)
    {
        var from = AppTime.ToDbText(_now() - (since ?? TimeSpan.FromHours(24)));

        var checkedCount = 0;
        var promoted = 0;
        var stillPrinting = 0;
        var failed = 0;
        var unknown = 0;

        var candidates = _repos.PrintTickets.All()
            .Where(t => t.Status is TicketStatus.Unconfirmed or TicketStatus.Fail)
            .Where(t => string.CompareOrdinal(t.CreatedAt, from) >= 0)
            .Where(t => ParseJobIds(t.JobIds).Count > 0)
            .ToArray();

        foreach (var ticket in candidates)
        {
            checkedCount++;

            var verdict = RecheckTicket(ticket);

            switch (verdict)
            {
                case RecheckVerdict.Delivered:
                    PromoteToSuccess(ticket);
                    promoted++;
                    break;

                case RecheckVerdict.Failed:
                    MarkStillFailed(ticket);
                    failed++;
                    break;

                case RecheckVerdict.StillPrinting:
                    stillPrinting++;
                    break;

                default:
                    unknown++;
                    break;
            }
        }

        if (promoted > 0)
        {
            _sink.Report(
                Steps.PrintKitchen,
                StepVerdict.Ok,
                $"与打印后台核对：{promoted} 张纸已确认出来（原来的「未确认」已改正）",
                orderId: null,
                orderNo: null,
                detail: null,
                _now);
        }

        return new SpoolSyncResult(checkedCount, promoted, stillPrinting, failed, unknown);
    }

    /// <summary>
    /// 一张工单的所有作业一起判：有一个没离队就还在打，有一个带错误位就是失败。
    /// </summary>
    /// <remarks>
    /// 顺序：<b>失败优先于仍在打印</b>（缺纸/脱机的作业不会自己好，先说出来人才能去处理），
    /// <b>查不动优先于一切</b>（不知道就不能改状态）。
    /// </remarks>
    private RecheckVerdict RecheckTicket(PrintTicket ticket)
    {
        var jobIds = ParseJobIds(ticket.JobIds);
        var printerName = ticket.PrinterName ?? string.Empty;

        var anyFailed = false;
        var anyStill = false;
        var anyUnknown = false;

        foreach (var jobId in jobIds)
        {
            var probe = _probe(printerName, jobId);
            var one = SpoolJobProbe.Recheck(probe.StillQueued, probe.Status, probe.LookupFailed);

            switch (one)
            {
                case RecheckVerdict.Failed:
                    anyFailed = true;
                    break;

                case RecheckVerdict.StillPrinting:
                    anyStill = true;
                    break;

                case RecheckVerdict.Unknown:
                    anyUnknown = true;
                    break;
            }
        }

        if (anyUnknown)
        {
            return RecheckVerdict.Unknown;
        }

        if (anyFailed)
        {
            return RecheckVerdict.Failed;
        }

        return anyStill ? RecheckVerdict.StillPrinting : RecheckVerdict.Delivered;
    }

    /// <summary>把"其实已经打出来"的工单改成成功，并留一条日志</summary>
    private void PromoteToSuccess(PrintTicket ticket)
    {
        var verifiedAt = AppTime.ToDbText(_now());

        ticket.Status = TicketStatusSuccess;
        ticket.ErrMsg = null;
        ticket.VerifiedAt = verifiedAt;
        _repos.PrintTickets.Update(ticket, ticket.Id);

        TryRecordLog(
            ticket.OrderId,
            JobKitchen,
            OriginalPrinter(ticket),
            (int)(ticket.PaperCols ?? KitchenSlipTemplate.DefaultCols),
            (int)ticket.ItemCount,
            PrintVerdict.AllDelivered,
            $"与打印后台核对确认：纸已出（工单 {ticket.TicketNo}）",
            ticket.OperatorId ?? 0);
    }

    /// <summary>核对发现作业确实带错误位：保持/改成失败，并把原因写清</summary>
    /// <remarks>
    /// 只在本来就失败或未确认的工单上调用；原因不清空，避免把"缺纸"的信息抹掉。
    /// </remarks>
    private void MarkStillFailed(PrintTicket ticket)
    {
        var reason = string.IsNullOrWhiteSpace(ticket.ErrMsg)
            ? "与打印后台核对：作业带错误位（缺纸/脱机/暂停），没打出来"
            : ticket.ErrMsg;

        ticket.Status = TicketStatus.Fail;
        ticket.ErrMsg = reason;
        _repos.PrintTickets.Update(ticket, ticket.Id);
    }
}

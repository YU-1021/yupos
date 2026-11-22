using YuPos.Application.Common;
using YuPos.Domain.Entities;

namespace YuPos.Application.Printing;

/// <summary>
/// 打印服务的**文案与判定**（<see cref="PrintService"/> 的分部文件）。
/// </summary>
/// <remarks>
/// <para>
/// 这里只有纯函数：给张数出状态、给张数出人话、给结论出上报档位。
/// 抽出来的理由是它们**最常被改**（文案三天两头调），而改动时不希望
/// 在一千多行的编排代码里翻找。纯函数没有副作用，改文案不会碰到打印逻辑。
/// </para>
/// <para>
/// <b>为什么这几条是 public static</b>：开发机上没有热敏打印机，
/// "已提交未确认"这一档只能靠纯函数直接验算（见 <c>PrintOutcomeVerdictTests</c>）。
/// </para>
/// </remarks>
public sealed partial class PrintService
{
    /// <summary>
    /// 按三种结局给工单定状态（<c>SUCCESS</c> 只能由"全部确认"得到）。
    /// </summary>
    /// <remarks>
    /// 公开成静态方法是为了能在没有真打印机的情况下直接验算：
    /// 这台开发机上没有热敏机，"已提交未确认"这一档只能靠纯函数钉死。
    /// </remarks>
    public static string TicketStatusOf(int confirmed, int submitted, int total) =>
        confirmed >= total ? TicketStatusSuccess
        : confirmed + submitted <= 0 ? TicketStatusFail
        : TicketStatus.Unconfirmed;

    /// <summary>
    /// 一句话说清这一批纸到底怎么了。
    /// </summary>
    /// <remarks>
    /// <b>必须把"已确认"和"已提交未确认"分开数</b>：
    /// 合成一句"已出 3 张"就是把"可能没出来"说成了"出来了"。
    /// </remarks>
    public static string Describe(int confirmed, int submitted, int total, string failuresText)
    {
        if (confirmed >= total)
        {
            return $"已出 {total} 张（已确认出纸）";
        }

        var missing = total - confirmed - submitted;

        var parts = new List<string>(3);

        if (confirmed > 0)
        {
            parts.Add($"已确认 {confirmed} 张");
        }

        if (submitted > 0)
        {
            // **不说"失败"**：这几张多半已经在队列里等着出纸了，
            // 说成失败会有人去补打一张，厨房就收到两份同样的单。
            // 程序会在几秒后回打印后台核对，出来就自动改成成功。
            parts.Add($"已提交待确认 {submitted} 张（正在与打印队列核对，纸出来了会自动转成已打印）");
        }

        if (missing > 0)
        {
            parts.Add($"未送达 {missing} 张");
        }

        var summary = $"共 {total} 张：{string.Join("，", parts)}";

        return string.IsNullOrWhiteSpace(failuresText) ? summary : $"{summary}。原因：{failuresText}";
    }

    /// <summary>打印结论 → 通用步骤判定（中央上报用）</summary>
    private static StepVerdict VerdictToStep(PrintVerdict verdict) => verdict switch
    {
        PrintVerdict.AllDelivered => StepVerdict.Ok,
        PrintVerdict.NothingToDo => StepVerdict.Ok,
        PrintVerdict.PartlyDelivered => StepVerdict.Degraded,
        _ => StepVerdict.Failed
    };
}

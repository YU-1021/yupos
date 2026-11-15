using System.Diagnostics.CodeAnalysis;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Common;

/// <summary>
/// 一个关键步骤的判定结论。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要分四档而不是"成功/失败"两档</b>：收银台最怕的不是"明确失败"，
/// 而是<b>"其实没成、程序却显示成了"</b>（小票没出来显示已出、钱没收到显示已收）。
/// 所以"做到了但没能确认"必须是一个独立档位 —— 它既不是成功，也不是失败，
/// 而是"人得去看一眼"。
/// </para>
/// <list type="bullet">
///   <item><b><see cref="Ok"/></b>：有证据证明成立了（打印后台确认作业完成、微信明确返回成功）。</item>
///   <item><b><see cref="Degraded"/></b>：动作发出去了，结果没证实（作业还在队列里）。</item>
///   <item><b><see cref="Failed"/></b>：明确没成，可以放心重做。</item>
///   <item><b><see cref="Unknown"/></b>：状态不明，<b>只能人工核对，绝不能重做</b>
///     （钱可能已经收了、纸可能已经出来了）。</item>
/// </list>
/// </remarks>
public enum StepVerdict
{
    /// <summary>已确认成立</summary>
    Ok,

    /// <summary>做到了但没确认（需要人看一眼）</summary>
    Degraded,

    /// <summary>明确没成</summary>
    Failed,

    /// <summary>状态不明，必须人工核对</summary>
    Unknown
}

/// <summary>
/// 一次关键步骤的留痕（谁、哪一步、什么结论、证据）。
/// </summary>
/// <param name="Step">步骤名，见 <see cref="Steps"/></param>
/// <param name="Verdict">判定</param>
/// <param name="OrderId">关联订单 id（能关联时）</param>
/// <param name="OrderNo">单号（给人看的那个）</param>
/// <param name="Message">给人看的说明</param>
/// <param name="Detail">给排障看的细节（异常原文、Win32 错误、微信 err_code）</param>
/// <param name="At">发生时间</param>
public sealed record CriticalEvent(
    string Step,
    StepVerdict Verdict,
    long? OrderId,
    string? OrderNo,
    string Message,
    string? Detail,
    DateTime At);

/// <summary>
/// 关键步骤的中央上报口。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么用委托而不是接口</b>：Application 层不认识 App 层的日志与告警条
/// （架构测试 <c>LayerDependencyTests</c> 盯着这条线）。用
/// <c>Action&lt;CriticalEvent&gt;</c> 一样的委托，装配时接上即可，
/// 不引入容器、也不破坏分层。
/// </para>
/// <para>
/// <b>上报失败绝不能影响业务</b>：见 <see cref="CriticalSinkExtensions.Report"/>。
/// </para>
/// </remarks>
public delegate void CriticalSink(CriticalEvent e);

/// <summary>关键步骤名字常量（日志与告警条按它归组，避免各处手写字符串）</summary>
public static class Steps
{
    public const string PrintKitchen = "print.kitchen";
    public const string PrintReceipt = "print.receipt";
    public const string PrintReprint = "print.reprint";
    public const string PayCash = "pay.cash";
    public const string PayWechat = "pay.wechat";
    public const string PaySettle = "pay.settle";
}

/// <summary>上报的小工具（吞掉异常的那一层）。</summary>
public static class CriticalSinkExtensions
{
    /// <summary>
    /// 上报一次关键步骤；<paramref name="sink"/> 为 null 时什么也不做。
    /// </summary>
    /// <remarks>
    /// <b>这里必须吞掉所有异常</b>：上报发生在收款成功之后、出单成功之后，
    /// 如果因为"写日志失败/告警条炸了"把异常抛回业务路径，
    /// 就会出现"钱已经收了、界面却说收款失败"——正是这次要消灭的问题。
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "上报是旁路：它自己出错绝不能反过来让一笔已完成的收款/出单失败。")]
    public static void Report(
        this CriticalSink? sink,
        string step,
        StepVerdict verdict,
        string message,
        long? orderId = null,
        string? orderNo = null,
        string? detail = null,
        Func<DateTime>? now = null)
    {
        if (sink is null)
        {
            return;
        }

        try
        {
            sink(new CriticalEvent(
                step,
                verdict,
                orderId,
                orderNo,
                message,
                detail,
                (now ?? (() => AppTime.Now))()));
        }
        catch
        {
            // 见方法注释：旁路不许影响业务
        }
    }
}

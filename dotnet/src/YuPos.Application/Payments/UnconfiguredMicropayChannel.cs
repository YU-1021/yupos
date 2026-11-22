using YuPos.Domain.Payments;

namespace YuPos.Application.Payments;

/// <summary>
/// "还没配商户资料"时用的通道：三个动作一律明确回答"未配置"。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要有它，而不是直接不接通道</b>：
/// 收银页可能因为各种原因（快捷键、扫码枪回车）走到收款流程。
/// 那时如果抛 <see cref="NullReferenceException"/>，界面会弹"程序出错了"——
/// 而真实情况只是"还没填商户号"，人会被吓一跳且完全不知道该干什么。
/// </para>
/// <para>
/// 它的回答会被 <see cref="PaymentService"/> 当成"明确失败"处理：
/// 不写流水、不轮询、不撤销，只把原因显示出来。
/// </para>
/// </remarks>
public sealed class UnconfiguredMicropayChannel : IMicropayChannel
{
    /// <summary>未配置时不该有"撤销"这种能力 —— 让上层直接走人工核对分支</summary>
    public bool CanReverse => false;

    /// <summary>给界面看的原因</summary>
    public string Reason { get; }

    public UnconfiguredMicropayChannel(string reason) =>
        Reason = string.IsNullOrWhiteSpace(reason) ? "还没配置微信支付商户资料" : reason;

    public Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(NotConfigured());

    public Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken) =>
        Task.FromResult(NotConfigured());

    public Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken) =>
        Task.FromResult(NotConfigured());

    private MicropayCall NotConfigured() =>
        new(
            new WxPayResponse(
                WxReturnCode.Success,
                null,
                WxReturnCode.Fail,
                "NOT_CONFIGURED",
                Reason,
                null,
                null),
            RawRequest: null,
            RawResponse: null,
            HttpStatus: 0,
            CostMs: 0);
}

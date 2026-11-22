using YuPos.Domain.Payments;

namespace YuPos.Application.Payments;

/// <summary>
/// 模拟付款码通道（Dev 模式）：不联网、不扣钱，用于演练各条分支。
///
/// <para>
/// <b>场景由商户单号的末位决定</b>（不是付款码）：一份订单从下单到查单到撤销
/// 全程必须是同一个场景，否则前后判定会自相矛盾。单号里带着当天序号，稳定可复现。
/// </para>
///
/// <list type="table">
///   <item><term>1</term><description>先"支付中"，第 2 次查单成功（顾客输完密码）</description></item>
///   <item><term>2</term><description>余额不足，明确失败</description></item>
///   <item><term>3</term><description>一直支付中 → 45 秒超时 → 撤销成功（没收到钱）</description></item>
///   <item><term>4</term><description>一直支付中 → 撤销时没应答 → 转人工核对</description></item>
///   <item><term>5</term><description>下单没有应答（超时）→ 查单成功（钱其实收到了）</description></item>
///   <item><term>6</term><description>撤销后查单发现已付款（撤销与成功撞在一起）</description></item>
///   <item><term>其它</term><description>下单直接成功</description></item>
/// </list>
/// </summary>
public sealed class MockMicropayChannel : IMicropayChannel
{
    private readonly Dictionary<string, long> _queryCount = new(StringComparer.Ordinal);

    public bool CanReverse { get; init; } = true;

    public Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        MicropayCall call = LastDigitOf(request.OutTradeNo) switch
        {
            '2' => Fail("NOTENOUGH", "余额不足"),
            '1' or '3' or '4' or '6' => UserPaying(),
            '5' => Network(),
            _ => Success(TxId(request.OutTradeNo))
        };

        return Task.FromResult(call);
    }

    public Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken)
    {
        var count = _queryCount.TryGetValue(outTradeNo, out var c) ? c + 1 : 1;
        _queryCount[outTradeNo] = count;

        MicropayCall call = LastDigitOf(outTradeNo) switch
        {
            // 第 2 次查单才成功
            '1' => count >= 2 ? Query(WxTradeState.Success) : Query(WxTradeState.UserPaying),

            // 一直等到超时
            '3' or '4' => Query(WxTradeState.UserPaying),

            // 下单超时但钱其实收到了 / 撤销的同时付款成功
            '5' or '6' => Query(WxTradeState.Success),

            _ => Query(WxTradeState.Success)
        };

        return Task.FromResult(call);
    }

    public Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken)
    {
        // 4 号场景：撤销接口一直没应答（验证"再撤一次"与"转人工核对"）
        MicropayCall call = LastDigitOf(outTradeNo) == '4'
            ? Network()
            : new MicropayCall(
                new WxPayResponse(WxReturnCode.Success, "OK", WxReturnCode.Success, null, null, "MICROPAY", null),
                "simulated reverse",
                WxReturnCode.Success, // 原始响应占位：模拟通道不解析自己造的这段文本
                200,
                80);

        return Task.FromResult(call);
    }

    private static char LastDigitOf(string? outTradeNo) =>
        string.IsNullOrEmpty(outTradeNo) ? '0' : outTradeNo[^1];

    private static string TxId(string outTradeNo) => "SIM" + outTradeNo;

    private static MicropayCall Success(string txId) =>
        new(new WxPayResponse(WxReturnCode.Success, "OK", WxReturnCode.Success, null, null, "MICROPAY", txId),
            "simulated micropay",
            WxReturnCode.Success, // 原始响应占位（不参与判定）
            200,
            70);

    private static MicropayCall UserPaying() =>
        new(new WxPayResponse(WxReturnCode.Success, "OK", WxReturnCode.Fail, WxTradeState.UserPaying, "顾客支付中", "MICROPAY", null),
            "simulated micropay",
            WxTradeState.UserPaying, // 原始响应占位（不参与判定）
            200,
            90);

    private static MicropayCall Fail(string errCode, string message) =>
        new(new WxPayResponse(WxReturnCode.Success, "OK", WxReturnCode.Fail, errCode, message, "MICROPAY", null),
            "simulated micropay",
            errCode,
            200,
            60);

    private static MicropayCall Network() =>
        new(default, "simulated micropay", null, 0, 30000, "网络超时（模拟）");

    private static MicropayCall Query(string tradeState) =>
        new(new WxPayResponse(WxReturnCode.Success, "OK", WxReturnCode.Success, null, null, "MICROPAY",
                tradeState == WxTradeState.Success ? "SIMTX" : null),
            "simulated query",
            tradeState,
            200,
            50,
            null,
            tradeState,
            null);
}

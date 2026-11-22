namespace YuPos.Domain.Payments;

/// <summary>付款码支付（被扫）的响应分类。</summary>
public enum MicropayKind
{
    /// <summary>支付成功</summary>
    Success,

    /// <summary>结果未知，必须转主动查询（顾客在输密码 / 微信超时）</summary>
    NeedQuery,

    /// <summary>明确失败，不要轮询</summary>
    Fail
}

/// <summary>微信返回的原始字段（已从 XML 解析出来的最小集合）。</summary>
/// <param name="ReturnCode">通信层结果：SUCCESS / FAIL</param>
/// <param name="ReturnMsg">通信层失败原因</param>
/// <param name="ResultCode">业务层结果：SUCCESS / FAIL</param>
/// <param name="ErrCode">业务错误码</param>
/// <param name="ErrCodeDes">业务错误描述</param>
/// <param name="TradeType">交易类型，被扫应为 MICROPAY</param>
/// <param name="TransactionId">微信支付订单号（成功后才有）</param>
public readonly record struct WxPayResponse(
    string? ReturnCode,
    string? ReturnMsg,
    string? ResultCode,
    string? ErrCode,
    string? ErrCodeDes,
    string? TradeType,
    string? TransactionId);

/// <summary>分类结果。</summary>
/// <param name="Kind">该走哪条路</param>
/// <param name="ErrCode">错误码（成功时为空）</param>
/// <param name="Message">可直接展示给收银员的中文说明</param>
public readonly record struct MicropayOutcome(MicropayKind Kind, string? ErrCode, string Message)
{
    public bool IsSuccess => Kind == MicropayKind.Success;

    public bool NeedsQuery => Kind == MicropayKind.NeedQuery;

    public bool IsFail => Kind == MicropayKind.Fail;
}

/// <summary>
/// 付款码支付响应分类。
///
/// <para>
/// <b>这段判断直接决定"会不会丢钱"，所以规则写得很保守：</b>
/// </para>
/// <list type="number">
///   <item>通信失败（<c>return_code != SUCCESS</c>）→ 明确失败。
///     连微信都没连上，不可能扣款成功。</item>
///   <item><c>result_code = SUCCESS</c> → <b>钱已经收到了</b>。
///     此时只有两种可能：交易类型是 MICROPAY（正常成功），
///     或者类型不合预期（转查询确认）。<b>无论哪种都不允许判成"明确失败"</b> ——
///     判失败等于放走一个已经付了款的客人。</item>
///   <item>业务失败时按错误码分类：属于"结果未知"（用户支付中/系统超时/银行异常）→ 转查询；
///     属于"明确失败" → 明确失败，不轮询。</item>
///   <item><b>其余未识别错误码 → 一律按"结果未知"转查询</b>。
///     宁可多查几次，也不能把"可能已扣款"当成失败。</item>
/// </list>
/// </summary>
public static class MicropayClassifier
{
    public static MicropayOutcome Classify(WxPayResponse response)
    {
        if (!string.Equals(response.ReturnCode, WxReturnCode.Success, StringComparison.Ordinal))
        {
            return new MicropayOutcome(
                MicropayKind.Fail,
                response.ReturnCode,
                string.IsNullOrWhiteSpace(response.ReturnMsg) ? "通信失败" : response.ReturnMsg!);
        }

        var code = string.IsNullOrEmpty(response.ErrCode) ? "UNKNOWN" : response.ErrCode!;
        var message = WeChatErrorCodes.ToText(code, response.ErrCodeDes);

        if (string.Equals(response.ResultCode, WxReturnCode.Success, StringComparison.Ordinal))
        {
            // 走到这里说明通信与业务都成功：钱已经收到
            if (string.Equals(response.TradeType, "MICROPAY", StringComparison.Ordinal) ||
                string.IsNullOrEmpty(response.TradeType))
            {
                return new MicropayOutcome(MicropayKind.Success, null, "支付成功");
            }

            // 钱收到但交易类型不合预期（例如返回 NATIVE）：不判失败，转查询把事实查清楚
            return new MicropayOutcome(
                MicropayKind.NeedQuery,
                code,
                $"支付结果异常（交易类型 {response.TradeType}），正在确认");
        }

        if (code == "UNKNOWN")
        {
            // 业务失败但没给错误码：同样按结果未知处理
            return new MicropayOutcome(MicropayKind.NeedQuery, code, message);
        }

        if (WeChatErrorCodes.IsUnknownResult(code))
        {
            return new MicropayOutcome(MicropayKind.NeedQuery, code, message);
        }

        if (WeChatErrorCodes.IsDefiniteFail(code))
        {
            return new MicropayOutcome(MicropayKind.Fail, code, message);
        }

        return new MicropayOutcome(MicropayKind.NeedQuery, code, message);
    }
}

/// <summary>主动查询订单的结论。</summary>
public enum QueryKind
{
    /// <summary>支付成功，可以落单</summary>
    Success,

    /// <summary>还在支付中，继续等</summary>
    Waiting,

    /// <summary>失败/关闭/已撤销，收钱无望</summary>
    Failed,

    /// <summary>查询本身出错（网络等），不算失败，交给下一轮</summary>
    Inconclusive
}

/// <summary>主动查询的结论。</summary>
/// <param name="Kind">结论</param>
/// <param name="TradeState">微信侧交易状态</param>
/// <param name="Message">中文说明</param>
public readonly record struct OrderQueryOutcome(QueryKind Kind, string? TradeState, string Message);

/// <summary>
/// 主动查询结果分类（对应 <c>/pay/orderquery</c> 的 <c>trade_state</c>）。
/// </summary>
public static class OrderQueryClassifier
{
    /// <summary>终态失败：钱没收到，可以放开客人</summary>
    private static readonly IReadOnlySet<string> FailedStates = new HashSet<string>(StringComparer.Ordinal)
    {
        "PAYERROR",
        "CLOSED",
        "REVOKED",
        "REFUND"
    };

    public static OrderQueryOutcome Classify(string? returnCode, string? tradeState, string? tradeStateDesc, string? errCode = null)
    {
        if (!string.Equals(returnCode, WxReturnCode.Success, StringComparison.Ordinal))
        {
            // 查询失败不等于支付失败：网络抖一下就判定失败会真的丢钱
            return new OrderQueryOutcome(
                QueryKind.Inconclusive,
                tradeState,
                WeChatErrorCodes.ToText(errCode, "查询支付状态失败，稍后重试"));
        }

        if (string.Equals(tradeState, WxTradeState.Success, StringComparison.Ordinal))
        {
            return new OrderQueryOutcome(QueryKind.Success, tradeState, "支付成功");
        }

        if (!string.IsNullOrEmpty(tradeState) && FailedStates.Contains(tradeState))
        {
            return new OrderQueryOutcome(
                QueryKind.Failed,
                tradeState,
                string.IsNullOrWhiteSpace(tradeStateDesc) ? "支付失败" : tradeStateDesc!);
        }

        // USERPAYING / NOTPAY / 其它：继续等
        return new OrderQueryOutcome(QueryKind.Waiting, tradeState, "顾客支付中，等待确认…");
    }
}

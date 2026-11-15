namespace YuPos.Domain.Payments;

/// <summary>
/// 微信支付错误码的语义分类与中文文案。
///
/// <para>
/// <b>为什么必须区分"明确失败"与"结果未知"</b>：扫码收款有个绕不开的现实问题 ——
/// 网络断了、微信超时了，钱到底扣没扣？这两类错误码要走的流程完全不同：
/// </para>
/// <list type="bullet">
///   <item><b>明确失败</b>（余额不足、付款码过期）→ 直接告诉收银员换方式，<b>不要</b>去轮询；</item>
///   <item><b>结果未知</b>（系统超时、银行异常、顾客正在输密码）→ <b>必须</b>主动查询确认，
///     绝不能凭"没有明确成功"就当失败放客人走 —— 那是丢钱。</item>
/// </list>
///
/// <para>未识别的错误码一律按"结果未知"处理（保守），这是安全方向。</para>
/// </summary>
public static class WeChatErrorCodes
{
    /// <summary>明确的支付确认失败：不应进入轮询重试</summary>
    public static readonly IReadOnlySet<string> DefiniteFail = new HashSet<string>(StringComparer.Ordinal)
    {
        // ORDERPAID / ORDERREVERSED / OUT_TRADE_NO_USED 刻意**不在这里**：
        // 这三个码说明"这一单在微信侧已经有状态了"（已支付/已撤销/单号被用过），
        // 而它的钱可能已经在微信手里。判成"明确失败"会把这种事实编码成"没收到钱"：
        // 订单永远停在待支付，而对账的两道网（未决流水 / 已结账单）都覆盖不到它。
        // 走"结果未知 → 查单"这条路才对：查单会告诉我们真相，是成功就正常结账。
        "PARAM_ERROR",
        "NOAUTH",
        "AUTHCODEEXPIRE",
        "NOTENOUGH",
        "NOTSUPORTCARD",
        "ORDERCLOSED",
        "AUTH_CODE_ERROR",
        "AUTH_CODE_INVALID",
        "XML_FORMAT_ERROR",
        "REQUIRE_POST_METHOD",
        "SIGNERROR",
        "LACK_PARAMS",
        "NOT_UTF8",
        "BUYER_MISMATCH",
        "APPID_NOT_EXIST",
        "MCHID_NOT_EXIST",
        "APPID_MCHID_NOT_MATCH",
        "INVALID_REQUEST",
        "TRADE_ERROR"
    };

    /// <summary>"支付结果未知"错误码：必须立即转查询</summary>
    public static readonly IReadOnlySet<string> UnknownResult = new HashSet<string>(StringComparer.Ordinal)
    {
        "SYSTEMERROR",
        "BANKERROR",
        "USERPAYING"
    };

    private static readonly IReadOnlyDictionary<string, string> Text =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SYSTEMERROR"] = "微信支付系统超时，正在确认支付结果",
            ["PARAM_ERROR"] = "请求参数有误，请联系技术支持",
            ["ORDERPAID"] = "该订单号已支付，请勿重复收款",
            ["NOAUTH"] = "商户未开通付款码支付权限",
            ["AUTHCODEEXPIRE"] = "顾客付款码已过期，请顾客刷新后重新扫码",
            ["NOTENOUGH"] = "顾客余额不足，请更换支付方式",
            ["NOTSUPORTCARD"] = "该银行卡不支持此支付方式，请顾客换卡",
            ["ORDERCLOSED"] = "订单已关闭，请重新下单",
            ["ORDERREVERSED"] = "订单已撤销，请重新收款",
            ["BANKERROR"] = "银行系统异常，正在确认支付结果",
            ["USERPAYING"] = "顾客正在输入支付密码",
            ["AUTH_CODE_ERROR"] = "付款码错误，请重新扫码",
            ["AUTH_CODE_INVALID"] = "所扫条码不是微信付款码，请确认",
            ["SIGNERROR"] = "签名校验失败，请检查商户 API 密钥",
            ["LACK_PARAMS"] = "缺少必要参数，请检查商户配置",
            ["OUT_TRADE_NO_USED"] = "商户订单号重复，请勿重复提交",
            ["APPID_MCHID_NOT_MATCH"] = "appid 与商户号不匹配，请检查商户配置",
            ["INVALID_REQUEST"] = "无效请求，请检查商户权限与频率限制",
            ["TRADE_ERROR"] = "交易失败，请确认顾客账号状态",
            ["REVERSE_EXPIRE"] = "订单超过 7 天撤销有效期，请改用退款"
        };

    /// <summary>错误码转中文文案；未收录时用兜底文案</summary>
    public static string ToText(string? code, string? fallback = null)
    {
        if (!string.IsNullOrEmpty(code) && Text.TryGetValue(code, out var text))
        {
            return text;
        }

        return string.IsNullOrWhiteSpace(fallback) ? "微信支付返回未知错误" : fallback;
    }

    public static bool IsDefiniteFail(string? code) =>
        !string.IsNullOrEmpty(code) && DefiniteFail.Contains(code);

    public static bool IsUnknownResult(string? code) =>
        !string.IsNullOrEmpty(code) && UnknownResult.Contains(code);
}

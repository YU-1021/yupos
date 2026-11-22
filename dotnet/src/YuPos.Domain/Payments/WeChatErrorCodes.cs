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
        "TRADE_ERROR",

        // ── APIv3 的写法 ──
        // v3 把几个码改成了下划线风格（NOTENOUGH → NOT_ENOUGH 等）。
        // 两套都收：旧日志里是 v2 的码，新请求回来的是 v3 的码，
        // 差一个下划线就会让"余额不足"掉进"结果未知"——
        // 于是顾客明明没钱，收银员却要陪着等 45 秒再撤销。
        "NOT_ENOUGH",
        "AUTH_CODE_EXPIRE",

        // 本程序自己的码：还没配商户资料。**明确失败** ——
        // 请求压根没发出去，不可能有交易，绝不能让它转成"查单轮询 45 秒"。
        "NOT_CONFIGURED"
    };

    /// <summary>"支付结果未知"错误码：必须立即转查询</summary>
    /// <remarks>
    /// <b><c>ORDER_NOT_EXIST</c> 也在这里</b>：查单说"订单不存在"看起来像"没付"，
    /// 但下单请求可能还在路上、或刚提交还没落库 —— 官方规则要求继续查而不是判失败。
    /// 判失败的代价是放走一个可能已经付了钱的客人；多查几次的代价只是几秒。
    /// </remarks>
    public static readonly IReadOnlySet<string> UnknownResult = new HashSet<string>(StringComparer.Ordinal)
    {
        "SYSTEMERROR",
        "BANKERROR",
        "USERPAYING",
        "ORDER_NOT_EXIST",
        "ORDERNOTEXIST"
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
            ["SIGNERROR"] = "签名校验失败，请检查商户证书与私钥是否配错",
            ["LACK_PARAMS"] = "缺少必要参数，请检查商户配置",
            ["OUT_TRADE_NO_USED"] = "商户订单号重复，请勿重复提交",
            ["APPID_MCHID_NOT_MATCH"] = "appid 与商户号不匹配，请检查商户配置",
            ["INVALID_REQUEST"] = "无效请求，请检查商户权限与频率限制",
            ["TRADE_ERROR"] = "交易失败，请确认顾客账号状态",
            ["REVERSE_EXPIRE"] = "订单超过 7 天撤销有效期，请改用退款",

            // ── APIv3 ──
            ["NOT_ENOUGH"] = "顾客余额不足，请更换支付方式",
            ["AUTH_CODE_EXPIRE"] = "顾客付款码已过期，请顾客刷新后重新扫码",
            ["ORDER_NOT_EXIST"] = "微信侧还没有这笔订单，正在确认",
            ["SIGN_VERIFY_FAILED"] = "微信应答验签失败，结果不可信 —— 已按未确认处理，请人工核对",
            ["NOT_CONFIGURED"] = "还没配置微信支付商户资料，请到「设置 → 微信支付」填好后重试"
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

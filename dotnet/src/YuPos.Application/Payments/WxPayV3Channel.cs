using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YuPos.Domain.Payments;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Payments;

/// <summary>
/// 调通 APIv3 所需的全部材料（从配置 + 证书目录装配出来）。
/// </summary>
/// <param name="BaseUrl">接口域名，如 <c>https://api.mch.weixin.qq.com</c></param>
/// <param name="MchId">商户号</param>
/// <param name="AppId">公众号/小程序 AppID</param>
/// <param name="SerialNo">商户 API 证书序列号（大写十六进制，从证书读出）</param>
/// <param name="PrivateKeyPem">商户 API 私钥（PEM 原文）</param>
/// <param name="PublicKeyPem">微信支付公钥（PEM 原文）</param>
/// <param name="PublicKeyId">微信支付公钥 ID</param>
public sealed record WxPayV3Options(
    string BaseUrl,
    string MchId,
    string AppId,
    string SerialNo,
    string PrivateKeyPem,
    string PublicKeyPem,
    string PublicKeyId)
{
    /// <summary>
    /// 从配置与证书目录装配；缺什么就说清缺什么。
    /// </summary>
    /// <param name="config">配置里的微信段</param>
    /// <param name="configDirectory">配置目录（证书在它下面的 <c>cert/</c>）</param>
    /// <param name="problem">缺什么／哪里不对；装配成功时为空串</param>
    /// <returns>装配成功返回选项；否则 null</returns>
    /// <remarks>
    /// <b>为什么不用异常</b>：这是"还没配好"的常态，不是程序错误。
    /// 收银页在没配好时应当直接禁用微信收款并说明原因，而不是弹一堆异常。
    /// </remarks>
    public static WxPayV3Options? TryCreate(
        AppSettings.WxPaySection config,
        string configDirectory,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);

        if (string.IsNullOrWhiteSpace(config.MchId))
        {
            problem = "没填商户号";
            return null;
        }

        if (string.IsNullOrWhiteSpace(config.AppId))
        {
            problem = "没填 AppID";
            return null;
        }

        if (string.IsNullOrWhiteSpace(config.ApiV3Key) || config.ApiV3Key.Length != 32)
        {
            problem = "APIv3 密钥必须是 32 位字符";
            return null;
        }

        if (string.IsNullOrWhiteSpace(config.WeChatPayPublicKeyId))
        {
            problem = "没填微信支付公钥 ID";
            return null;
        }

        var state = WxPayCertificates.Describe(
            configDirectory,
            config.MerchantCertFile,
            config.MerchantKeyFile,
            config.WeChatPayPublicKeyFile);

        if (!state.Ok || state.SerialNo is null)
        {
            problem = state.Message;
            return null;
        }

        var keyPath = WxPayCertificates.Resolve(configDirectory, config.MerchantKeyFile);
        var pubPath = WxPayCertificates.Resolve(configDirectory, config.WeChatPayPublicKeyFile);

        var privateKeyPem = WxPayCertificates.ReadPrivateKeyPem(keyPath);
        var publicKeyPem = WxPayCertificates.ReadPrivateKeyPem(pubPath);

        if (privateKeyPem is null || publicKeyPem is null)
        {
            problem = "证书文件读不出来（权限或编码问题）";
            return null;
        }

        problem = string.Empty;

        return new WxPayV3Options(
            string.IsNullOrWhiteSpace(config.ApiBase) ? "https://api.mch.weixin.qq.com" : config.ApiBase,
            config.MchId.Trim(),
            config.AppId.Trim(),
            state.SerialNo,
            privateKeyPem,
            publicKeyPem,
            config.WeChatPayPublicKeyId.Trim());
    }
}

/// <summary>
/// 微信支付 APIv3 · 付款码支付（被扫）通道。
/// </summary>
/// <remarks>
/// <para>
/// <b>只实现传输层</b>。三个动作对应微信三个接口，返回的
/// <see cref="WxPayResponse"/> 是<b>协议中立</b>的形状：
/// v3 的 JSON 字段在这里翻译成 <c>return_code / result_code / err_code</c> 那套语义，
/// 于是上层的 <see cref="MicropayClassifier"/>、<see cref="MicropayPollPolicy"/>、
/// 以及 <see cref="PaymentService"/> 里那套"状态不明就查单再撤销"的流程
/// <b>一行都不用改</b>。
/// </para>
/// <para>
/// <b>每个应答都要验签</b>（见 <see cref="WeChatPayV3Verifier"/>）。验不过不是"网络错误"，
/// 而是"这个回答不可信"—— 那样会退化成"未知状态"，继续查单，绝不会据此结账。
/// </para>
/// <para>
/// <b>金额是整数分</b>：v3 的 <c>amount.total</c> / <c>total</c> 都是分，
/// 本地也按分算，中间不经过任何浮点。
/// </para>
/// </remarks>
public sealed class WxPayV3Channel : IMicropayChannel, IDisposable
{
    private const string PathMicropay = "/v3/pay/transactions/codepay";
    private const string PathQueryPrefix = "/v3/pay/transactions/out-trade-no/";
    private const string PathReverseSuffix = "/reverse";

    /// <summary>单个请求的超时。付款码支付要快：卡住就是在让顾客排队。</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly WxPayV3Options _options;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _now;
    private bool _disposed;

    /// <summary>生产用：自带 <see cref="HttpClientHandler"/></summary>
    public WxPayV3Channel(WxPayV3Options options)
        : this(options, new HttpClientHandler(), now: null)
    {
    }

    /// <summary>测试用：注入 <see cref="HttpMessageHandler"/> 与时钟，全程不联网</summary>
    public WxPayV3Channel(WxPayV3Options options, HttpMessageHandler handler, Func<DateTimeOffset>? now = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(handler);

        _http = new HttpClient(handler, disposeHandler: false) { Timeout = RequestTimeout };
        _now = now ?? (() => DateTimeOffset.Now);
    }

    /// <summary>
    /// 能不能自动撤销。
    /// </summary>
    /// <remarks>
    /// v3 的撤销接口与其它接口用同一套签名，不额外要证书 ——
    /// 所以只要配置齐了就总是能撤销（v2 时代"没证书就撤不了"的约束在 v3 不存在了）。
    /// </remarks>
    public bool CanReverse => true;

    /// <inheritdoc />
    public Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var body = new JsonObject
        {
            ["appid"] = _options.AppId,
            ["mchid"] = _options.MchId,
            ["description"] = request.Body,
            ["out_trade_no"] = request.OutTradeNo,
            ["total"] = request.TotalCent,
            ["payer"] = new JsonObject { ["auth_code"] = request.AuthCode }
        }.ToJsonString();

        return SendAsync(
            HttpMethod.Post,
            PathMicropay,
            body,
            // 留痕时付款码要脱敏：日志可能被导出、被截图
            RawRequestFor(body, request.AuthCode),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outTradeNo);

        var path = PathQueryPrefix
            + Uri.EscapeDataString(outTradeNo)
            + "?mchid=" + Uri.EscapeDataString(_options.MchId);

        return SendAsync(HttpMethod.Get, path, body: null, rawRequest: $"GET {path}", cancellationToken);
    }

    /// <inheritdoc />
    public Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outTradeNo);

        var path = PathQueryPrefix + Uri.EscapeDataString(outTradeNo) + PathReverseSuffix;
        var body = new JsonObject { ["mchid"] = _options.MchId }.ToJsonString();

        return SendAsync(HttpMethod.Post, path, body, RawRequestFor(body, authCode: null), cancellationToken);
    }

    // ─────────────────────────── 内部 ───────────────────────────

    private async Task<MicropayCall> SendAsync(
        HttpMethod method,
        string path,
        string? body,
        string? rawRequest,
        CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;

        try
        {
            using var request = new HttpRequestMessage(method, _options.BaseUrl + path);

            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("Authorization", BuildAuthorization(method.Method, path, body));

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            // **必须用原文验签**：反序列化再序列化出来的字节和微信签的不是同一串
            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var status = (long)response.StatusCode;
            var cost = Environment.TickCount64 - started;

            var verify = WeChatPayV3Verifier.Check(
                HeaderOf(response, "Wechatpay-Timestamp"),
                HeaderOf(response, "Wechatpay-Nonce"),
                HeaderOf(response, "Wechatpay-Signature"),
                HeaderOf(response, "Wechatpay-Serial"),
                rawBody,
                _options.PublicKeyPem,
                _options.PublicKeyId,
                _now());

            if (!verify.Ok)
            {
                // 应答不可信 → 交给上层当"未知状态"处理（继续查单），绝不据此结账
                return new MicropayCall(
                    new WxPayResponse(
                        WxReturnCode.Success,
                        null,
                        WxReturnCode.Fail,
                        "SIGN_VERIFY_FAILED",
                        verify.Message,
                        null,
                        null),
                    rawRequest,
                    rawBody,
                    status,
                    cost);
            }

            return new MicropayCall(
                Translate(rawBody, status),
                rawRequest,
                rawBody,
                status,
                cost,
                TradeState: TradeStateOf(rawBody),
                TradeStateDesc: MessageOf(rawBody));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // 网络层没拿到应答 —— **绝不能当成支付失败**：钱可能已经扣了。
            // PaymentService 见到 TransportError 会走"查单确认"这条正确路径。
            return new MicropayCall(
                default,
                rawRequest,
                RawResponse: null,
                HttpStatus: 0,
                CostMs: Environment.TickCount64 - started,
                TransportError: ex is TaskCanceledException or OperationCanceledException
                    ? $"等待微信应答超时（{RequestTimeout.TotalSeconds:0} 秒）"
                    : ex.Message);
        }
    }

    /// <summary>
    /// 把 v3 的 JSON 应答翻译成协议中立的 <see cref="WxPayResponse"/>。
    /// </summary>
    /// <remarks>
    /// 翻译原则：<b>只有 <c>trade_state=SUCCESS</c> 才算成功</b>；
    /// 其余一切（含 4xx/5xx、支付中、已关闭）都落到 <c>result_code=FAIL</c> 加一个错误码，
    /// 由 <see cref="MicropayClassifier"/> 按错误码决定"明确失败"还是"转查单"。
    /// 5xx 特意映射成 <c>SYSTEMERROR</c>（属于"结果未知"）：
    /// 网关报错时交易可能已经处理，当成失败就是放走一个付了钱的客人。
    /// </remarks>
    private static WxPayResponse Translate(string rawBody, long httpStatus)
    {
        var tradeState = TradeStateOf(rawBody);

        if (httpStatus is >= 200 and < 300 && string.Equals(tradeState, WxTradeState.Success, StringComparison.Ordinal))
        {
            return new WxPayResponse(
                WxReturnCode.Success,
                null,
                WxReturnCode.Success,
                null,
                null,
                "MICROPAY",
                TransactionIdOf(rawBody));
        }

        if (httpStatus >= 500)
        {
            // 微信侧系统错误：交易状态不明 → 交给上层查单
            return new WxPayResponse(
                WxReturnCode.Success,
                null,
                WxReturnCode.Fail,
                "SYSTEMERROR",
                MessageOf(rawBody) ?? $"微信返回 HTTP {httpStatus}",
                null,
                null);
        }

        // 4xx 业务错误，或 2xx 但交易未成功（USERPAYING / NOTPAY / CLOSED / REVOKED / PAYERROR）
        var errCode = CodeOf(rawBody) ?? tradeState ?? $"HTTP_{httpStatus}";

        return new WxPayResponse(
            WxReturnCode.Success,
            null,
            WxReturnCode.Fail,
            errCode,
            MessageOf(rawBody),
            null,
            TransactionIdOf(rawBody));
    }

    private string BuildAuthorization(string method, string path, string? body)
    {
        var timestamp = WeChatPayV3Signer.TimestampOf(_now());
        var nonce = WeChatPayV3Signer.NewNonce();

        var message = WeChatPayV3Signer.BuildMessage(method, path, timestamp, nonce, body);
        var signature = WeChatPayV3Signer.Sign(message, _options.PrivateKeyPem);

        return WeChatPayV3Signer.BuildAuthorization(
            _options.MchId,
            _options.SerialNo,
            nonce,
            timestamp,
            signature);
    }

    private static string? HeaderOf(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static string? CodeOf(string json)
    {
        try
        {
            return JsonNode.Parse(json)?["code"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? MessageOf(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);

            return node?["message"]?.GetValue<string>()
                ?? node?["trade_state_desc"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TradeStateOf(string json)
    {
        try
        {
            return JsonNode.Parse(json)?["trade_state"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TransactionIdOf(string json)
    {
        try
        {
            return JsonNode.Parse(json)?["transaction_id"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 组装留痕用的请求串：把 <c>auth_code</c> 换成前 2 后 2 的掩码。
    /// </summary>
    /// <remarks>
    /// 付款码是顾客的支付凭据，短时间内可重复使用。日志会被导出成诊断包、
    /// 会被截图发到群里求助 —— 留着完整的码等于把顾客的钱包贴出去。
    /// </remarks>
    private static string RawRequestFor(string body, string? authCode)
    {
        if (string.IsNullOrEmpty(authCode))
        {
            return body;
        }

        var masked = authCode.Length <= 4
            ? "****"
            : authCode[..2] + new string('*', authCode.Length - 4) + authCode[^2..];

        return body.Replace(authCode, masked, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _http.Dispose();
    }
}

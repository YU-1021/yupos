using System.Security.Cryptography;
using System.Text;

namespace YuPos.Application.Payments;

/// <summary>
/// 微信支付 APIv3 请求签名。
/// </summary>
/// <remarks>
/// <para>
/// <b>规则来自官方文档</b>（
/// https://pay.weixin.qq.com/doc/v3/merchant/4012365334
/// 「请求参数里带Path参数，如何计算签名」）。签名串是<b>五行</b>，
/// 每行以 <c>\n</c> 结尾，<b>包括最后一行</b>：
/// </para>
/// <code>
/// HTTP请求方法\n
/// URL\n
/// 请求时间戳\n
/// 请求随机串\n
/// 请求报文主体\n
/// </code>
///
/// <para>
/// 用商户 API 证书私钥做 <c>SHA256 with RSA</c> 签名，再 Base64。
/// 请求头形如：
/// </para>
/// <code>
/// Authorization: WECHATPAY2-SHA256-RSA2048 mchid="…",nonce_str="…",signature="…",timestamp="…",serial_no="…"
/// </code>
///
/// <para>
/// <b>两个最容易错的地方</b>（官方文档专门强调过）：
/// </para>
/// <list type="bullet">
///   <item>签名串的换行是 <c>\n</c>（0x0A），不是 <c>\r\n</c>；少一个或多一个都会验签失败</item>
///   <item>正文是空时要<b>只留一个换行</b>（第五行是空行），不能省掉这一行</item>
/// </list>
/// </remarks>
public static class WeChatPayV3Signer
{
    /// <summary>认证类型（固定值）</summary>
    public const string Scheme = "WECHATPAY2-SHA256-RSA2048";

    /// <summary>
    /// 构造待签名串。
    /// </summary>
    /// <param name="method">HTTP 方法，必须<b>大写</b></param>
    /// <param name="url">请求的绝对路径 + 查询串（含开头的 <c>/</c>）</param>
    /// <param name="timestamp">秒级时间戳</param>
    /// <param name="nonce">随机串</param>
    /// <param name="body">请求体；GET 或空体时传 null/空</param>
    public static string BuildMessage(
        string method,
        string url,
        string timestamp,
        string nonce,
        string? body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestamp);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);

        return $"{method.ToUpperInvariant()}\n{url}\n{timestamp}\n{nonce}\n{body ?? string.Empty}\n";
    }

    /// <summary>
    /// 用商户 API 证书私钥签名（<c>SHA256 with RSA</c> + Base64）。
    /// </summary>
    /// <param name="message">待签名串（<see cref="BuildMessage"/> 的产物）</param>
    /// <param name="privateKeyPem">PKCS#8 PEM 私钥（<c>-----BEGIN PRIVATE KEY-----</c>）</param>
    public static string Sign(string message, string privateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPem);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);

        var signature = rsa.SignData(
            Encoding.UTF8.GetBytes(message),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        return Convert.ToBase64String(signature);
    }

    /// <summary>
    /// 构造 <c>Authorization</c> 请求头的值。
    /// </summary>
    /// <param name="mchId">商户号</param>
    /// <param name="serialNo">商户 API 证书序列号（**不是**平台证书序列号）</param>
    /// <param name="nonce">随机串（与签名串里的一致）</param>
    /// <param name="timestamp">时间戳（与签名串里的一致）</param>
    /// <param name="signature">签名值</param>
    public static string BuildAuthorization(
        string mchId,
        string serialNo,
        string nonce,
        string timestamp,
        string signature)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mchId);
        ArgumentException.ThrowIfNullOrWhiteSpace(serialNo);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestamp);
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);

        return $"{Scheme} mchid=\"{mchId}\",nonce_str=\"{nonce}\","
            + $"signature=\"{signature}\",timestamp=\"{timestamp}\",serial_no=\"{serialNo}\"";
    }

    /// <summary>
    /// 生成一个 32 位十六进制随机串（官方推荐 16 字节随机数的十六进制表示）。
    /// </summary>
    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <summary>秒级时间戳（微信会拒绝很久以前发起的请求，机器时间要准）</summary>
    public static string TimestampOf(DateTimeOffset moment) =>
        moment.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
}

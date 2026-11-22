using System.Security.Cryptography;
using System.Text;

namespace YuPos.Application.Payments;

/// <summary>应答验签的结论。</summary>
public enum WxVerifyVerdict
{
    /// <summary>签名有效</summary>
    Valid,

    /// <summary>应答里没有签名头（不该发生；按不可信处理）</summary>
    MissingHeaders,

    /// <summary><c>Wechatpay-Serial</c> 与本机配置的公钥 ID 对不上</summary>
    SerialMismatch,

    /// <summary>时间戳偏差过大 —— 可能是重放</summary>
    Expired,

    /// <summary>签名对不上（报文被改过，或公钥不是微信的那把）</summary>
    BadSignature,

    /// <summary>本机公钥读不动</summary>
    BadPublicKey
}

/// <summary>一次验签的结果。</summary>
/// <param name="Verdict">结论</param>
/// <param name="Message">给人看的说明（失败时直接上界面）</param>
public sealed record WxVerifyResult(WxVerifyVerdict Verdict, string Message)
{
    /// <summary>是否通过</summary>
    public bool Ok => Verdict == WxVerifyVerdict.Valid;
}

/// <summary>
/// 微信支付 APIv3 的**应答验签**。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层不是可选项</b>：付款码收款的应答里写着"这笔钱到账了"。没有验签，
/// 任何能截获/伪造这个 HTTP 应答的东西（代理、恶意软件、甚至一台手滑改了 hosts 的机器）
/// 都能让收银员对着一个假"成功"把客人放走 —— 而钱根本没到。
/// 本项目历史上真的吃过"界面显示成功、其实没成"的亏。
/// </para>
/// <para>
/// 验签串是<b>三行</b>，每行以 <c>\n</c> 结尾，<b>包括最后一行</b>：
/// </para>
/// <code>
/// Wechatpay-Timestamp\n
/// Wechatpay-Nonce\n
/// 应答报文主体\n
/// </code>
/// <para>
/// 时间戳偏差超过 5 分钟一律拒绝：否则一个旧应答可以被原样重放一年。
/// </para>
/// </remarks>
public static class WeChatPayV3Verifier
{
    /// <summary>允许的时间偏差（秒）。官方建议 5 分钟。</summary>
    public const int MaxSkewSeconds = 300;

    /// <summary>构造待验签串</summary>
    public static string BuildMessage(string timestamp, string nonce, string body) =>
        $"{timestamp}\n{nonce}\n{body}\n";

    /// <summary>
    /// 用微信支付公钥验签（<c>SHA256 with RSA</c>，PKCS#1 v1.5，Base64 签名）。
    /// </summary>
    /// <param name="message">待验签串</param>
    /// <param name="signatureBase64">应答头里的签名值</param>
    /// <param name="publicKeyPem">微信支付公钥（PEM）</param>
    public static bool Verify(string message, string signatureBase64, string publicKeyPem)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signatureBase64);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPem);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicKeyPem);

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        return rsa.VerifyData(
            Encoding.UTF8.GetBytes(message),
            signature,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
    }

    /// <summary>
    /// 完整校验一个应答：头齐全 → 时间新鲜 → 公钥 ID 对得上 → 签名有效。
    /// </summary>
    /// <param name="timestamp">应答头 <c>Wechatpay-Timestamp</c></param>
    /// <param name="nonce">应答头 <c>Wechatpay-Nonce</c></param>
    /// <param name="signature">应答头 <c>Wechatpay-Signature</c></param>
    /// <param name="serial">应答头 <c>Wechatpay-Serial</c></param>
    /// <param name="body">应答报文原文（**不能是重新序列化过的**，一个空格不同就验不过）</param>
    /// <param name="publicKeyPem">本机配置的微信支付公钥</param>
    /// <param name="configuredPublicKeyId">本机配置的公钥 ID</param>
    /// <param name="now">当前时间（测试可注入）</param>
    public static WxVerifyResult Check(
        string? timestamp,
        string? nonce,
        string? signature,
        string? serial,
        string body,
        string publicKeyPem,
        string configuredPublicKeyId,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(timestamp)
            || string.IsNullOrWhiteSpace(nonce)
            || string.IsNullOrWhiteSpace(signature)
            || string.IsNullOrWhiteSpace(serial))
        {
            return new WxVerifyResult(
                WxVerifyVerdict.MissingHeaders,
                "应答没有签名头，已按不可信处理（不结账，请人工核对）");
        }

        if (!long.TryParse(timestamp, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var unix))
        {
            return new WxVerifyResult(WxVerifyVerdict.MissingHeaders, "应答的时间戳格式不对，已按不可信处理");
        }

        var skew = Math.Abs(now.ToUnixTimeSeconds() - unix);
        if (skew > MaxSkewSeconds)
        {
            return new WxVerifyResult(
                WxVerifyVerdict.Expired,
                $"应答时间与本机相差 {skew} 秒（上限 {MaxSkewSeconds}），可能是重放；请先校正系统时间");
        }

        // 公钥 ID 对不上说明本机拿的不是微信当前那把公钥 —— 换过公钥、或填错了 ID
        if (!string.IsNullOrWhiteSpace(configuredPublicKeyId)
            && !string.Equals(serial, configuredPublicKeyId, StringComparison.OrdinalIgnoreCase))
        {
            return new WxVerifyResult(
                WxVerifyVerdict.SerialMismatch,
                $"应答公钥 ID（{serial}）与本机配置（{configuredPublicKeyId}）不一致；"
                + "请到商户平台下载最新的微信支付公钥与公钥 ID");
        }

        bool ok;
        try
        {
            ok = Verify(BuildMessage(timestamp, nonce, body), signature, publicKeyPem);
        }
        catch (CryptographicException)
        {
            return new WxVerifyResult(WxVerifyVerdict.BadPublicKey, "本机的微信支付公钥读不出来，请检查 cert 目录里的文件");
        }

        return ok
            ? new WxVerifyResult(WxVerifyVerdict.Valid, "验签通过")
            : new WxVerifyResult(
                WxVerifyVerdict.BadSignature,
                "应答签名对不上 —— 报文可能被改过，或公钥不是微信的那把。已按不可信处理（不结账）");
    }
}

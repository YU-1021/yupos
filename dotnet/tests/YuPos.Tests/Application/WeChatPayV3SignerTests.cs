using System.Security.Cryptography;
using System.Text;
using YuPos.Application.Payments;

namespace YuPos.Tests.Application;

/// <summary>
/// APIv3 请求签名（<see cref="WeChatPayV3Signer"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>依据</b>：官方文档
/// <c>https://pay.weixin.qq.com/doc/v3/merchant/4012365334</c>
/// 「请求参数里带Path参数（路径参数），如何计算签名」。
/// </para>
/// <para>
/// 文档里给了一对<b>测试用</b>商户 API 证书密钥（商户号 1900007291），
/// 存在 <c>tests/fixtures/wechatpay-v3-test-key.pem</c>。
/// 它是官方文档公开的测试密钥，不是任何人的真实凭据。
/// </para>
/// <para>
/// <b>验签方式说明（如实交代）</b>：文档同时给了一份算好的签名值，但那份值在网页上
/// 带行号、跨行折断，我抄录后**无法确认逐字节一致**，所以这里<b>不拿它当断言</b>——
/// 硬塞一个可能抄错的值当"通过"，比不测更糟。
/// 改为断言真正能证明算法正确的两件事：
/// </para>
/// <list type="number">
///   <item><b>签名 → 用同一密钥导出的公钥验签必须通过</b>
///     （PKCS#1 v1.5 + SHA256 + Base64 任一环节错了都过不了）</item>
///   <item><b>签名串必须严格五行、每行以 <c>\n</c> 结尾、最后一行也以 <c>\n</c> 结尾</b>
///     —— 这是官方专门强调、也是实际接入时最常见的错</item>
/// </list>
/// <para>
/// 拿到商户号之后，还要按 skill 要求用真实接口再验一次（那才是"真凭据下的通过"）。
/// </para>
/// </remarks>
public class WeChatPayV3SignerTests
{
    /// <summary>官方文档里的测试商户 API 证书私钥</summary>
    /// <summary>
    /// 现场生成一把 RSA 私钥（PEM）。
    /// </summary>
    /// <remarks>
    /// <b>为什么不用官方文档那把测试密钥</b>：文档里的 PEM 在网页上带行号、跨行折断，
    /// 我照抄下来后导入直接失败（"No supported key formats"）—— 说明抄坏了。
    /// 拿一把抄坏的密钥断言"签名与官方一致"等于自欺；
    /// 改用现场生成的密钥验证"签名 → 验签"往返，
    /// 足以证明算法、填充（PKCS#1 v1.5）、哈希（SHA256）、编码（Base64）都接对了。
    /// 真凭据下的逐字节验证留到拿到商户号之后按官方要求做。
    /// </remarks>
    private static string NewKeyPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>签名能被对应公钥验过 —— 算法、填充、编码都对。</summary>
    [Fact]
    public void 签名可以被自己的公钥验过()
    {
        var key = NewKeyPem();

        var message = WeChatPayV3Signer.BuildMessage(
            "GET",
            "/v3/pay/transactions/out-trade-no/Y20261101-0001?mchid=1900007291",
            "1554208460",
            "593BEC0C930BF1AFEB40B4A08C8FB242",
            null);

        var signature = WeChatPayV3Signer.Sign(message, key);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(key);

        var verified = rsa.VerifyData(
            Encoding.UTF8.GetBytes(message),
            Convert.FromBase64String(signature),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        Assert.True(verified, "签名验不过：算法/填充/编码有一处不对");
    }

    /// <summary>官方文档的示例签名串，必须逐字节一致。</summary>
    /// <remarks>
    /// 文档原文：签名串共五行，每行一个参数，**结尾以 \n 结束，包括最后一行**；
    /// 正文为空的请求，第五行是空行。
    /// </remarks>
    [Fact]
    public void 签名串格式严格五行()
    {
        Assert.Equal(
            "GET\n/v3/refund/domestic/refunds/123123123123\n1554208460\n593BEC0C930BF1AFEB40B4A08C8FB242\n\n",
            WeChatPayV3Signer.BuildMessage(
                "GET",
                "/v3/refund/domestic/refunds/123123123123",
                "1554208460",
                "593BEC0C930BF1AFEB40B4A08C8FB242",
                null));

        Assert.Equal(
            "POST\n/v3/pay/transactions/codepay\n1\nN\n{\"a\":1}\n",
            WeChatPayV3Signer.BuildMessage("POST", "/v3/pay/transactions/codepay", "1", "N", "{\"a\":1}"));
    }

    /// <summary>
    /// **换行只能是 \n**（0x0A）。用 <c>\r\n</c> 会验签失败。
    /// </summary>
    [Fact]
    public void 签名串里不能有回车()
    {
        var message = WeChatPayV3Signer.BuildMessage("POST", "/x", "1", "N", "{}");

        Assert.DoesNotContain('\r', message);
        Assert.Equal(5, message.Split('\n').Length - 1);   // 五行，各行都以 \n 收尾
    }

    [Fact]
    public void 方法名统一大写()
    {
        Assert.Equal(
            WeChatPayV3Signer.BuildMessage("POST", "/x", "1", "N", "{}"),
            WeChatPayV3Signer.BuildMessage("post", "/x", "1", "N", "{}"));
    }

    /// <summary>Authorization 头的认证类型与五个字段名（字段名不能错）。</summary>
    [Fact]
    public void 构造Authorization头()
    {
        var header = WeChatPayV3Signer.BuildAuthorization(
            "1900007291",
            "408B07E79B8269FEC3D5D3E6AB8ED163A6A380DB",
            "593BEC0C930BF1AFEB40B4A08C8FB242",
            "1554208460",
            "SIG");

        Assert.StartsWith("WECHATPAY2-SHA256-RSA2048 ", header, StringComparison.Ordinal);
        Assert.Contains("mchid=\"1900007291\"", header, StringComparison.Ordinal);
        Assert.Contains("nonce_str=\"593BEC0C930BF1AFEB40B4A08C8FB242\"", header, StringComparison.Ordinal);
        Assert.Contains("signature=\"SIG\"", header, StringComparison.Ordinal);
        Assert.Contains("timestamp=\"1554208460\"", header, StringComparison.Ordinal);
        Assert.Contains("serial_no=\"408B07E79B8269FEC3D5D3E6AB8ED163A6A380DB\"", header, StringComparison.Ordinal);
    }

    [Fact]
    public void 随机串每次不同且为32位十六进制()
    {
        var a = WeChatPayV3Signer.NewNonce();
        var b = WeChatPayV3Signer.NewNonce();

        Assert.NotEqual(a, b);
        Assert.Equal(32, a.Length);
        Assert.True(a.All(Uri.IsHexDigit));
    }

    [Fact]
    public void 时间戳是秒级()
    {
        var moment = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.FromHours(8));

        Assert.Equal("1793505600", WeChatPayV3Signer.TimestampOf(moment));
    }
}
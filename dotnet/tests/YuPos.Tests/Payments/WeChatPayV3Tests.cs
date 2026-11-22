using System.Net;
using System.Security.Cryptography;
using System.Text;
using YuPos.Application.Payments;
using YuPos.Domain.Payments;

namespace YuPos.Tests.Payments;

/// <summary>
/// 微信支付 APIv3 的通道与验签。
/// </summary>
/// <remarks>
/// <para>
/// <b>这组用例一个网络包都不发</b>：全部通过注入 <see cref="HttpMessageHandler"/> 假实现，
/// 自己用临时生成的 RSA 密钥对签出"微信的应答"。所以它在任何机器、任何网络状态下都能跑。
/// </para>
/// <para>
/// 守的是两件事：
/// </para>
/// <list type="number">
///   <item><b>协议翻译对不对</b>：v3 的 JSON 要正确落到"成功 / 转查单 / 明确失败"三档上。
///     翻错一档的代价是"没付款显示已付款"或"付了款却说失败"。</item>
///   <item><b>验签真的拦得住</b>：改一个字节、换个时间、换个公钥都必须失败。
///     验签不过时绝不能据此结账。</item>
/// </list>
/// </remarks>
public class WeChatPayV3Tests
{
    private const string PublicKeyId = "PUB_KEY_ID_0114232134912410000000000000";

    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.FromHours(8));

    // ─────────────────────────── 验签 ───────────────────────────

    [Fact]
    public void 自签的应答能通过验签()
    {
        var (publicPem, privatePem) = NewKeyPair();
        var body = """{"trade_state":"SUCCESS"}""";
        var (timestamp, nonce, signature) = SignBody(body, privatePem, Now);

        var result = WeChatPayV3Verifier.Check(
            timestamp, nonce, signature, PublicKeyId, body, publicPem, PublicKeyId, Now);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(WxVerifyVerdict.Valid, result.Verdict);
    }

    [Fact]
    public void 报文被改一个字符就验不过()
    {
        var (publicPem, privatePem) = NewKeyPair();
        var body = """{"trade_state":"SUCCESS"}""";
        var (timestamp, nonce, signature) = SignBody(body, privatePem, Now);

        var result = WeChatPayV3Verifier.Check(
            timestamp, nonce, signature, PublicKeyId,
            """{"trade_state":"FAIL"}""", publicPem, PublicKeyId, Now);

        Assert.False(result.Ok);
        Assert.Equal(WxVerifyVerdict.BadSignature, result.Verdict);
    }

    [Fact]
    public void 时间戳差超过五分钟就拒绝()
    {
        var (publicPem, privatePem) = NewKeyPair();
        var body = """{"trade_state":"SUCCESS"}""";

        // 用 6 分钟前的时间戳签名 —— 模拟"旧的应答被原样重放"
        var (timestamp, nonce, signature) = SignBody(body, privatePem, Now.AddSeconds(-400));

        var result = WeChatPayV3Verifier.Check(
            timestamp, nonce, signature, PublicKeyId, body, publicPem, PublicKeyId, Now);

        Assert.False(result.Ok);
        Assert.Equal(WxVerifyVerdict.Expired, result.Verdict);
    }

    [Fact]
    public void 公钥ID对不上就拒绝()
    {
        var (publicPem, privatePem) = NewKeyPair();
        var body = """{"trade_state":"SUCCESS"}""";
        var (timestamp, nonce, signature) = SignBody(body, privatePem, Now);

        var result = WeChatPayV3Verifier.Check(
            timestamp, nonce, signature, "PUB_KEY_ID_SOMETHING_ELSE",
            body, publicPem, PublicKeyId, Now);

        Assert.False(result.Ok);
        Assert.Equal(WxVerifyVerdict.SerialMismatch, result.Verdict);
    }

    [Fact]
    public void 缺签名头一律按不可信处理()
    {
        var (publicPem, _) = NewKeyPair();

        var result = WeChatPayV3Verifier.Check(
            null, null, null, null, "{}", publicPem, PublicKeyId, Now);

        Assert.False(result.Ok);
        Assert.Equal(WxVerifyVerdict.MissingHeaders, result.Verdict);
    }

    [Fact]
    public void 验签串是三行且末尾换行不能省()
    {
        // 注意：**应答验签是三行**（时间戳/随机串/报文），
        // 请求签名才是五行（方法/URL/时间戳/随机串/报文）—— 两者容易混。
        // 末尾换行都不能省，少一个就验不过。
        Assert.Equal("1\nn\n{\"a\":1}\n",
            WeChatPayV3Verifier.BuildMessage("1", "n", "{\"a\":1}"));
        Assert.Equal("1\nn\n\n",
            WeChatPayV3Verifier.BuildMessage("1", "n", string.Empty));
    }

    // ─────────────────────────── 协议翻译 ───────────────────────────

    [Fact]
    public async Task v3成功应答被判为支付成功()
    {
        var body = """{"trade_state":"SUCCESS","transaction_id":"4200001234","trade_type":"MICROPAY"}""";
        var call = await CallAsync(HttpStatusCode.OK, body);

        var outcome = MicropayClassifier.Classify(call.Response);

        Assert.Equal(MicropayKind.Success, outcome.Kind);
        Assert.Equal("4200001234", call.Response.TransactionId);
    }

    [Fact]
    public async Task v3支付中的应答转查单而不是判失败()
    {
        var body = """{"trade_state":"USERPAYING","trade_state_desc":"用户支付中"}""";
        var call = await CallAsync(HttpStatusCode.OK, body);

        var outcome = MicropayClassifier.Classify(call.Response);

        Assert.Equal(MicropayKind.NeedQuery, outcome.Kind);
    }

    [Fact]
    public async Task v3余额不足判明确失败()
    {
        // v3 的码带下划线（NOT_ENOUGH），与 v2 的 NOTENOUGH 不同 ——
        // 差一个下划线就会掉进"结果未知"，让顾客白等 45 秒
        var body = """{"code":"NOT_ENOUGH","message":"余额不足"}""";
        var call = await CallAsync(HttpStatusCode.BadRequest, body);

        var outcome = MicropayClassifier.Classify(call.Response);

        Assert.Equal(MicropayKind.Fail, outcome.Kind);
    }

    [Fact]
    public async Task v3服务端5xx按系统错误处理而不是判失败()
    {
        // 网关报错时交易可能已经处理：当成"明确失败"就是放走一个付了钱的客人
        var body = "<html>502 Bad Gateway</html>";
        var call = await CallAsync(HttpStatusCode.BadGateway, body);

        var outcome = MicropayClassifier.Classify(call.Response);

        Assert.Equal(MicropayKind.NeedQuery, outcome.Kind);
    }

    [Fact]
    public async Task 验签失败的应答不会被判成功()
    {
        // 用**另一把**私钥签名：形状完全正确、内容写着 SUCCESS，但签名对不上
        var (publicPem, _) = NewKeyPair();
        var (_, attackerPem) = NewKeyPair();

        var body = """{"trade_state":"SUCCESS","transaction_id":"FAKE"}""";
        var (timestamp, nonce, signature) = SignBody(body, attackerPem, Now);

        var call = await SendOneAsync(
            publicPem,
            HttpStatusCode.OK,
            body,
            timestamp,
            nonce,
            signature);

        Assert.NotNull(call.Response.ErrCode);
        Assert.Equal("SIGN_VERIFY_FAILED", call.Response.ErrCode);

        var outcome = MicropayClassifier.Classify(call.Response);
        Assert.NotEqual(MicropayKind.Success, outcome.Kind);
    }

    [Fact]
    public async Task 网络异常记成传输错误而不是失败()
    {
        var (publicPem, privatePem) = NewKeyPair();

        var handler = new FakeHandler((_, _) => throw new HttpRequestException("连不上 api.mch.weixin.qq.com"));
        var channel = new WxPayV3Channel(Options(publicPem, privatePem), handler, () => Now);

        var call = await channel.QueryAsync("Y20261122T0001", CancellationToken.None);

        Assert.NotNull(call.TransportError);
        Assert.Equal(0, call.HttpStatus);
    }

    [Fact]
    public async Task 留痕里看不到完整付款码()
    {
        var body = """{"trade_state":"USERPAYING"}""";
        var call = await CallAsync(HttpStatusCode.OK, body, authCode: "134567890123456789");

        Assert.NotNull(call.RawRequest);

        // 完整付款码绝不能出现在日志里：它会随诊断包被导出、被截图发群
        Assert.DoesNotContain("134567890123456789", call.RawRequest, StringComparison.Ordinal);
        Assert.Contains("13**************89", call.RawRequest, StringComparison.Ordinal);
    }

    // ─────────────────────────── 证书体检 ───────────────────────────

    [Fact]
    public void 证书缺失时说得清缺哪个()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wxcert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var state = WxPayCertificates.Describe(
                dir, "apiclient_cert.pem", "apiclient_key.pem", "pub_key.pem");

            Assert.False(state.Ok);
            Assert.Contains("apiclient_cert.pem", state.Message, StringComparison.Ordinal);
            Assert.Contains("apiclient_key.pem", state.Message, StringComparison.Ordinal);
            Assert.Contains("pub_key.pem", state.Message, StringComparison.Ordinal);
            // 只说"缺文件"不够：得告诉人往哪个目录放
            Assert.Contains("应放在", state.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 配置不齐时装配直接说清缺什么()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wxcfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = new YuPos.Domain.Runtime.AppSettings.WxPaySection();
            var options = WxPayV3Options.TryCreate(config, dir, out var problem);

            Assert.Null(options);
            Assert.Contains("商户号", problem, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ─────────────────────────── 脚手架 ───────────────────────────

    private static (string PublicPem, string PrivatePem) NewKeyPair()
    {
        using var rsa = RSA.Create(2048);

        return (rsa.ExportSubjectPublicKeyInfoPem(), rsa.ExportPkcs8PrivateKeyPem());
    }

    private static (string Timestamp, string Nonce, string Signature) SignBody(
        string body,
        string privatePem,
        DateTimeOffset moment)
    {
        const string nonce = "test-nonce-0001";
        var timestamp = WeChatPayV3Signer.TimestampOf(moment);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);

        var message = WeChatPayV3Verifier.BuildMessage(timestamp, nonce, body);
        var signature = rsa.SignData(
            Encoding.UTF8.GetBytes(message),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        return (timestamp, nonce, Convert.ToBase64String(signature));
    }

    private static WxPayV3Options Options(string publicPem, string privatePem) =>
        new(
            "https://api.mch.weixin.qq.com",
            "1900000109",
            "wx8888888888888888",
            "5157F09EFDC096DE15EBE81A47057A7232F1B8E1",
            privatePem,
            publicPem,
            PublicKeyId);

    /// <summary>用一对临时密钥发一次付款码请求（应答由自己签出）</summary>
    private static async Task<MicropayCall> CallAsync(
        HttpStatusCode status,
        string body,
        string? authCode = null)
    {
        var (publicPem, privatePem) = NewKeyPair();
        return await SendOneAsync(
            publicPem,
            status,
            body,
            signedBy: privatePem,
            authCode: authCode);
    }

    private static async Task<MicropayCall> SendOneAsync(
        string publicPem,
        HttpStatusCode status,
        string body,
        string signedBy,
        string? authCode = null)
    {
        var (timestamp, nonce, signature) = SignBody(body, signedBy, Now);

        return await SendOneAsync(publicPem, status, body, timestamp, nonce, signature, authCode);
    }

    private static async Task<MicropayCall> SendOneAsync(
        string publicPem,
        HttpStatusCode status,
        string body,
        string timestamp,
        string nonce,
        string signature,
        string? authCode = null)
    {
        // 私钥只用于给请求签名，测试里随便给一把（应答验签用的是 publicPem）
        var (_, requestSigningKey) = NewKeyPair();

        var handler = new FakeHandler((_, _) =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };

            response.Headers.TryAddWithoutValidation("Wechatpay-Timestamp", timestamp);
            response.Headers.TryAddWithoutValidation("Wechatpay-Nonce", nonce);
            response.Headers.TryAddWithoutValidation("Wechatpay-Signature", signature);
            response.Headers.TryAddWithoutValidation("Wechatpay-Serial", PublicKeyId);

            return response;
        });

        var channel = new WxPayV3Channel(Options(publicPem, requestSigningKey), handler, () => Now);

        return await channel.MicropayAsync(
            new MicropayRequest("Y20261122T0001", 1234, authCode ?? "134567890123456789", "大排档消费 2 人"),
            CancellationToken.None);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _responder;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            try
            {
                return Task.FromResult(_responder(request, cancellationToken));
            }
            catch (HttpRequestException ex)
            {
                // 假实现里"模拟断网"是同步抛的，要转成失败的任务，
                // 否则异常会在 await 之前就炸掉，测不到通道的 TransportError 分支
                return Task.FromException<HttpResponseMessage>(ex);
            }
        }
    }
}

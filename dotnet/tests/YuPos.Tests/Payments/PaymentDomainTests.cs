using YuPos.Domain;
using YuPos.Domain.Payments;

namespace YuPos.Tests.Payments;

/// <summary>
/// 付款码支付响应分类。对应旧版 <c>classifyMicropayResponse</c> 与自检里的
/// "余额不足给出明确失败文案""付款码 USERPAYING 返回等待"等断言。
///
/// <para>这组用例守的是"会不会丢钱"：把"结果未知"误判成失败，就会放走一个已经付了款的客人。</para>
/// </summary>
public class MicropayClassifierTests
{
    private static WxPayResponse Resp(
        string? returnCode = "SUCCESS",
        string? resultCode = "FAIL",
        string? errCode = null,
        string? tradeType = null,
        string? errCodeDes = null,
        string? returnMsg = null) =>
        new(returnCode, returnMsg, resultCode, errCode, errCodeDes, tradeType, null);

    [Fact]
    public void 通信失败是明确失败()
    {
        var outcome = MicropayClassifier.Classify(
            Resp(returnCode: "FAIL", returnMsg: "网络超时"));

        Assert.True(outcome.IsFail);
        Assert.Equal("网络超时", outcome.Message);
    }

    [Fact]
    public void 通信失败且无原因时给出兜底文案()
    {
        var outcome = MicropayClassifier.Classify(Resp(returnCode: "FAIL", returnMsg: null));

        Assert.True(outcome.IsFail);
        Assert.Equal("通信失败", outcome.Message);
    }

    [Theory]
    [InlineData("MICROPAY")]
    [InlineData(null)] // 有些返回不带 trade_type，按成功处理
    public void 业务成功且交易类型匹配时直接成功(string? tradeType)
    {
        var outcome = MicropayClassifier.Classify(
            Resp(resultCode: "SUCCESS", tradeType: tradeType));

        Assert.True(outcome.IsSuccess);
        Assert.Equal("支付成功", outcome.Message);
    }

    /// <summary>业务成功但交易类型不对：不能当成功落账，转为查询确认。</summary>
    [Theory]
    [InlineData("NATIVE")]
    [InlineData("JSAPI")]
    public void 业务成功但交易类型不符时转查询(string tradeType)
    {
        var outcome = MicropayClassifier.Classify(
            Resp(resultCode: "SUCCESS", tradeType: tradeType, errCode: "TRADE_ERROR"));

        Assert.True(outcome.NeedsQuery);
    }

    [Theory]
    [InlineData("USERPAYING")]
    [InlineData("SYSTEMERROR")]
    [InlineData("BANKERROR")]
    public void 结果未知的错误码必须转查询(string errCode)
    {
        var outcome = MicropayClassifier.Classify(Resp(errCode: errCode));

        Assert.True(outcome.NeedsQuery);
        Assert.Equal(errCode, outcome.ErrCode);
    }

    [Theory]
    [InlineData("NOTENOUGH")]
    [InlineData("AUTHCODEEXPIRE")]
    [InlineData("AUTH_CODE_INVALID")]
    [InlineData("NOAUTH")]
    [InlineData("PARAM_ERROR")]
    [InlineData("ORDERCLOSED")]
    public void 明确失败的错误码不轮询(string errCode)
    {
        var outcome = MicropayClassifier.Classify(Resp(errCode: errCode));

        Assert.True(outcome.IsFail);
    }

    /// <summary>
    /// **"这一单在微信侧已经有状态了"不能判成明确失败**，必须转查单。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>ORDERPAID</c> / <c>ORDERREVERSED</c> / <c>OUT_TRADE_NO_USED</c> 说明
    /// 这个商户单号在微信那边已经有结果了 —— 钱<b>可能已经在微信手里</b>。
    /// 判成"明确失败"会把这件事编码成"没收到钱"：订单永远停在待支付，
    /// 而对账的两道网（未决流水 / 已结账单）都覆盖不到它。
    /// </para>
    /// <para>
    /// 走"结果未知 → 查单"才对：查单会告诉我们真相，是成功就正常结账。
    /// 反向验证点：把这三个码放回 <c>DefiniteFail</c>，本用例必红。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("ORDERPAID")]
    [InlineData("ORDERREVERSED")]
    [InlineData("OUT_TRADE_NO_USED")]
    public void 已有交易状态的错误码必须转查单(string errCode)
    {
        var outcome = MicropayClassifier.Classify(Resp(errCode: errCode));

        Assert.False(outcome.IsFail);
        Assert.True(outcome.NeedsQuery);
    }

    /// <summary>
    /// 保守原则：没见过的错误码按"结果未知"处理。
    /// 反过来（当失败）就可能把已扣款的单放走。
    /// </summary>
    [Theory]
    [InlineData("SOME_NEW_CODE_WECHAT_ADDED")]
    [InlineData("WEIRD")]
    public void 未识别的错误码保守地转查询(string errCode)
    {
        var outcome = MicropayClassifier.Classify(Resp(errCode: errCode));

        Assert.True(outcome.NeedsQuery);
    }

    [Fact]
    public void 业务失败但没给错误码也转查询()
    {
        var outcome = MicropayClassifier.Classify(Resp(errCode: null));

        Assert.True(outcome.NeedsQuery);
        Assert.Equal("UNKNOWN", outcome.ErrCode);
    }

    [Fact]
    public void 错误文案优先用微信给的描述()
    {
        var outcome = MicropayClassifier.Classify(
            Resp(errCode: "NOTENOUGH", errCodeDes: "顾客零钱不足"));

        Assert.Equal("顾客余额不足，请更换支付方式", outcome.Message);
    }

    [Theory]
    [InlineData("NOTENOUGH", "顾客余额不足，请更换支付方式")]
    [InlineData("AUTHCODEEXPIRE", "顾客付款码已过期，请顾客刷新后重新扫码")]
    [InlineData("USERPAYING", "顾客正在输入支付密码")]
    [InlineData("SIGNERROR", "签名校验失败，请检查商户证书与私钥是否配错")]
    public void 常见错误码有可读中文文案(string code, string expected)
    {
        Assert.Equal(expected, WeChatErrorCodes.ToText(code));
    }

    [Fact]
    public void 未收录错误码用兜底文案()
    {
        Assert.Equal("微信支付返回未知错误", WeChatErrorCodes.ToText("NEW_CODE"));
        Assert.Equal("自定义描述", WeChatErrorCodes.ToText("NEW_CODE", "自定义描述"));
        Assert.Equal("微信支付返回未知错误", WeChatErrorCodes.ToText(null));
    }

    [Fact]
    public void 明确失败与结果未知两个集合不重叠()
    {
        Assert.Empty(WeChatErrorCodes.DefiniteFail.Intersect(WeChatErrorCodes.UnknownResult));
    }
}

/// <summary>主动查询结果分类。</summary>
public class OrderQueryClassifierTests
{
    [Fact]
    public void 交易成功()
    {
        var outcome = OrderQueryClassifier.Classify("SUCCESS", "SUCCESS", "支付成功");

        Assert.Equal(QueryKind.Success, outcome.Kind);
    }

    [Theory]
    [InlineData("PAYERROR")]
    [InlineData("CLOSED")]
    [InlineData("REVOKED")]
    [InlineData("REFUND")]
    public void 终态失败可以放开客人(string state)
    {
        var outcome = OrderQueryClassifier.Classify("SUCCESS", state, "支付失败");

        Assert.Equal(QueryKind.Failed, outcome.Kind);
    }

    [Theory]
    [InlineData("USERPAYING")]
    [InlineData("NOTPAY")]
    public void 还在支付中时继续等(string state)
    {
        var outcome = OrderQueryClassifier.Classify("SUCCESS", state, null);

        Assert.Equal(QueryKind.Waiting, outcome.Kind);
    }

    /// <summary>查询本身失败不等于支付失败：网络抖一下就判失败会真的丢钱。</summary>
    [Fact]
    public void 查询失败时结论为不确定而不是失败()
    {
        var outcome = OrderQueryClassifier.Classify("FAIL", null, null, "SYSTEMERROR");

        Assert.Equal(QueryKind.Inconclusive, outcome.Kind);
    }

    [Fact]
    public void 终态失败时用微信给的描述()
    {
        var outcome = OrderQueryClassifier.Classify("SUCCESS", "PAYERROR", "余额不足");

        Assert.Equal("余额不足", outcome.Message);
    }
}

/// <summary>轮询策略。对应旧版 <c>MICROPAY_POLL</c> 与自检的"3 秒 × 45 秒"断言。</summary>
public class MicropayPollPolicyTests
{
    [Fact]
    public void 轮询参数与需求一致()
    {
        Assert.Equal(3000, MicropayPollPolicy.IntervalMs);
        Assert.Equal(45000, MicropayPollPolicy.TimeoutMs);
        Assert.Equal(15000, MicropayPollPolicy.ReverseMinDelayMs);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(44999, false)]
    [InlineData(45000, true)]
    [InlineData(60000, true)]
    public void 超时判定(long elapsedMs, bool timedOut)
    {
        Assert.Equal(timedOut, MicropayPollPolicy.IsTimedOut(elapsedMs));
    }

    [Theory]
    [InlineData(0, 15000)]
    [InlineData(10000, 5000)]
    [InlineData(15000, 0)]
    [InlineData(45000, 0)]
    public void 撤销前的最短等待(long elapsedMs, int expectedWait)
    {
        Assert.Equal(expectedWait, MicropayPollPolicy.WaitBeforeReverseMs(elapsedMs));
    }

    [Fact]
    public void 有证书时超时走撤销()
    {
        Assert.Equal(TimeoutAction.Reverse, MicropayPollPolicy.DecideOnTimeout(canReverse: true));
    }

    [Fact]
    public void 无证书时超时转人工核对()
    {
        Assert.Equal(TimeoutAction.ManualCheck, MicropayPollPolicy.DecideOnTimeout(canReverse: false));
    }

    /// <summary>
    /// 撤销后必须再查一次：撤销与顾客付款有竞态，
    /// 不确认就可能出现"系统认为没收到钱、客人账单却扣了款"。
    /// </summary>
    [Fact]
    public void 撤销后必须再确认一次()
    {
        Assert.True(MicropayPollPolicy.ShouldVerifyAfterReverse());
    }

    [Theory]
    [InlineData(0, 3000)]
    [InlineData(44000, 1000)]
    [InlineData(45000, 0)]
    [InlineData(50000, 0)]
    public void 下一个查询间隔不超过剩余时间(long elapsedMs, int expectedDelay)
    {
        Assert.Equal(expectedDelay, MicropayPollPolicy.NextDelayMs(elapsedMs));
    }
}

/// <summary>付款码校验与脱敏。对应旧版 <c>validateAuthCode</c> / <c>maskAuthCode</c>。</summary>
public class AuthCodeTests
{
    [Theory]
    [InlineData("120061098828009401")]
    [InlineData("100000000000000000")]
    [InlineData("159999999999999999")]
    public void 合法付款码通过(string code)
    {
        Assert.True(AuthCode.TryNormalize(code, out var normalized, out var message));
        Assert.Equal(code, normalized);
        Assert.Empty(message);
    }

    [Fact]
    public void 校验时去掉首尾空白()
    {
        Assert.True(AuthCode.TryNormalize("  120061098828009401  ", out var normalized, out _));
        Assert.Equal("120061098828009401", normalized);
    }

    [Theory]
    [InlineData(null, "18 位数字")]
    [InlineData("", "18 位数字")]
    [InlineData("123", "18 位数字")]
    [InlineData("1200610988280094011", "18 位数字")]   // 19 位
    [InlineData("12006109882800940A", "18 位数字")]    // 含字母
    public void 长度或字符不符被拒绝(string? code, string expectedHint)
    {
        Assert.False(AuthCode.TryNormalize(code, out _, out var message));
        Assert.Contains(expectedHint, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("090061098828009401")] // 前缀 09
    [InlineData("160061098828009401")] // 前缀 16
    [InlineData("990061098828009401")]
    public void 前缀不在微信区间被拒绝(string code)
    {
        Assert.False(AuthCode.TryNormalize(code, out _, out var message));
        Assert.Contains("不是微信付款码", message, StringComparison.Ordinal);
    }

    [Fact]
    public void 校验失败时抛异常并带可读文案()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => AuthCode.RequireNormalize("123"));

        Assert.Contains("18 位数字", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 脱敏只保留后四位()
    {
        Assert.Equal("****9401", AuthCode.Mask("120061098828009401"));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("12", "**")]
    [InlineData("1234", "****")]
    public void 短码脱敏不泄露原值(string input, string expected)
    {
        Assert.Equal(expected, AuthCode.Mask(input));
    }

    [Fact]
    public void 脱敏结果里不含原始付款码()
    {
        const string code = "120061098828009401";
        var masked = AuthCode.Mask(code);

        Assert.DoesNotContain(code, masked, StringComparison.Ordinal);
        Assert.EndsWith(code[^4..], masked, StringComparison.Ordinal);
    }
}

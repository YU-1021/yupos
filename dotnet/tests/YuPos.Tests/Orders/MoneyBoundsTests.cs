using YuPos.Domain;

namespace YuPos.Tests.Orders;

/// <summary>
/// 金额与"元文本"的边界（审计 S3 / A22）。
/// </summary>
/// <remarks>
/// <para>
/// <b>守的是"解析失败不许变成 0 元，也不许把进程炸掉"</b>。
/// 原来 <see cref="Money.FromYuan"/> 直接 <c>(long)</c> 强转：
/// 扫码枪往"实收金额"里误扫一段 20 位数字，<c>decimal</c> 解析成功、乘 100 溢出，
/// 抛 <c>OverflowException</c> —— 那不是 <c>DomainException</c>，收银页接不住，
/// 会穿到全局兜底把整页重建（购物车和已选单一起丢）。
/// </para>
/// <para>
/// 反向验证点：把 <c>TryFromYuan</c> 的范围判断删掉，本文件三条全红。
/// </para>
/// </remarks>
public class MoneyBoundsTests
{
    [Fact]
    public void 超范围金额给业务异常而不是溢出()
    {
        // decimal 能表示这个数，但 ×100 之后装不进 long
        var ex = Assert.Throws<DomainValidationException>(() => Money.FromYuan(decimal.MaxValue / 100));

        Assert.Contains("超出范围", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 文本解析遇到超长数字返回失败不抛()
    {
        Assert.False(Money.TryParseYuan("79228162514264337593543950335", out var cents));
        Assert.Equal(0, cents);

        // 20 位（扫码枪误扫的典型长度）
        Assert.False(Money.TryParseYuan("12345678901234567890", out _));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(28, 2800)]
    [InlineData("28.5", 2850)]
    [InlineData("28.50", 2850)]
    [InlineData("99999", 9999900)]
    public void 正常金额照常解析(object input, long expected)
    {
        var text = input.ToString()!;

        Assert.True(Money.TryParseYuan(text, out var cents));
        Assert.Equal(expected, cents);
    }

    [Fact]
    public void 超过上限的文本被拒()
    {
        // 上限 = 99999 元（与界面口径一致）
        Assert.False(Money.TryParseYuan("100000", out _));
        Assert.True(Money.TryParseYuan("99999", out _));
    }

    [Theory]
    [InlineData("28.567")]
    [InlineData("abc")]
    [InlineData("12元")]
    [InlineData("-5")]
    [InlineData("")]
    public void 非法文本一律返回失败(string input)
    {
        Assert.False(Money.TryParseYuan(input, out _));
    }

    [Fact]
    public void 全角数字能识别()
    {
        Assert.True(Money.TryParseYuan("２８．５", out var cents));
        Assert.Equal(2850, cents);
    }
}

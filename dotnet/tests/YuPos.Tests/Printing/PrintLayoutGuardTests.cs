using YuPos.Hardware.Printing;

namespace YuPos.Tests.Printing;

/// <summary>
/// 打印排版与字节流净化（审计 A9 / A10）。
/// </summary>
/// <remarks>
/// <b>这两条都是"纸上看不出错、但顾客拿到的钱或信息不对"</b>：
/// 金额列右对齐用 <c>PadLeft</c>，超宽时从右边砍字符，`12800.00` 会变成 `12800.0`；
/// 备注里的 ESC 字符则会被打印机当成指令（复位/切纸/弹钱箱）。
/// </remarks>
public class PrintLayoutGuardTests
{
    /// <summary>金额列超宽时**不许把数字截短**。</summary>
    [Theory]
    [InlineData("12800.00")]
    [InlineData("123456.78")]
    public void 大额明细的金额不打折(string amount)
    {
        var line = TextLayout.FourCols("蒜蓉小龙虾", "128.00", "100", amount, width: 32);

        // 金额原样出现在行里（不会被截成 12800.0 之类）
        Assert.Contains(amount, line, StringComparison.Ordinal);
    }

    [Fact]
    public void 右对齐列超宽时从左边截断()
    {
        // 保留右端（小数部分比高位重要）
        Assert.Equal("0.00", TextLayout.PadLeft("12800.00", 4));
        Assert.Equal("2800.00", TextLayout.PadLeft("12800.00", 7));

        // 不超宽时行为不变
        Assert.Equal("  28.00", TextLayout.PadLeft("28.00", 7));
    }

    /// <summary>
    /// 备注里的控制字符**不能变成打印机指令**。
    /// </summary>
    /// <remarks>
    /// <c>\x1B@</c> 是复位、<c>\x1DVA</c> 是切纸、<c>\x1Bp</c> 能弹钱箱。
    /// 这些字符可能是从别的程序复制菜单/备注时带进来的。
    /// 注意构造器自己会写一条 <c>ESC @</c>（初始化），所以复位指令的<b>计数只能是 1</b>。
    /// </remarks>
    [Fact]
    public void 文本里的ESC序列不会被当成指令送入打印机()
    {
        var buffer = new EscPosBuilder(32)
            .Text("备注\x1B@切纸\x1DVA弹钱箱\x1Bp")
            .Build();

        Assert.Equal(1, Count(buffer, [0x1B, 0x40]));   // 只有构造器那条初始化
        Assert.Equal(0, Count(buffer, [0x1D, 0x56]));   // 不能多出切纸
        Assert.Equal(0, Count(buffer, [0x1B, 0x70]));   // 不能多出弹钱箱
    }

    [Fact]
    public void 回车被丢掉免得打出空行()
    {
        var withCr = new EscPosBuilder(32).Text("小炒肉\r\n").Build();
        var without = new EscPosBuilder(32).Text("小炒肉\n").Build();

        Assert.Equal(without, withCr);
    }

    /// <summary>小字行（字体 B）也要净化。</summary>
    [Fact]
    public void 小字行同样净化()
    {
        var buffer = new EscPosBuilder(32).Small("\x1B@").Build();

        Assert.Equal(1, Count(buffer, [0x1B, 0x40]));
    }

    private static int Count(byte[] haystack, byte[] needle)
    {
        var hits = 0;

        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            var hit = true;

            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    hit = false;
                    break;
                }
            }

            if (hit)
            {
                hits++;
            }
        }

        return hits;
    }
}

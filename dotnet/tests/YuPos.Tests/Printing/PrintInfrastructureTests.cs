using System.Text;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Printing;

/// <summary>
/// 小票排版工具。错一列，整张小票就歪了，所以逐项钉住。
/// </summary>
public class TextLayoutTests
{
    [Theory]
    [InlineData('a', 1)]
    [InlineData('1', 1)]
    [InlineData(' ', 1)]
    [InlineData('中', 2)]
    [InlineData('菜', 2)]
    [InlineData('（', 2)]   // 全角括号
    [InlineData('）', 2)]
    [InlineData('，', 2)]   // 全角逗号
    [InlineData('￥', 2)]
    [InlineData('▶', 1)]    // 箭头是窄字符（不在 CJK 区间）
    public void 显示宽度规则(char ch, int expected)
    {
        Assert.Equal(expected, TextLayout.Width(ch));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("abc", 3)]
    [InlineData("小炒肉", 6)]
    [InlineData("小炒肉 x1", 9)]          // 6 + 1 + 2
    [InlineData("蒜蓉小龙虾（大份）", 18)]
    public void 字符串显示宽度(string text, int expected)
    {
        Assert.Equal(expected, TextLayout.Width(text));
    }

    [Fact]
    public void 补空格按显示宽度而不是字符数()
    {
        // "小炒肉" 宽 6，补到 10 列要补 4 个空格（不是 7 个）
        Assert.Equal("小炒肉    ", TextLayout.PadRight("小炒肉", 10));
        Assert.Equal("    小炒肉", TextLayout.PadLeft("小炒肉", 10));
    }

    [Fact]
    public void 截断不会把汉字切成半个()
    {
        // "小炒肉" 宽 6，限 5 列只能放下 2 个字（宽 4）
        Assert.Equal("小炒", TextLayout.Truncate("小炒肉", 5));
        Assert.Equal("小炒肉", TextLayout.Truncate("小炒肉", 6));
        Assert.Equal(string.Empty, TextLayout.Truncate("小炒肉", 1));
    }

    [Fact]
    public void 两列排版右侧贴边()
    {
        var line = TextLayout.TwoCols("单号", "Y20261031-0001", 32);

        Assert.Equal(32, TextLayout.Width(line));
        Assert.EndsWith("Y20261031-0001", line, StringComparison.Ordinal);
        Assert.StartsWith("单号", line, StringComparison.Ordinal);
    }

    [Fact]
    public void 两列排版右侧过长时不挤掉左侧()
    {
        var line = TextLayout.TwoCols("单号", new string('X', 40), 32);

        // 右侧原样输出（旧版行为），左侧被压到 0 宽
        Assert.EndsWith(new string('X', 40), line, StringComparison.Ordinal);
    }

    [Fact]
    public void 三列排版总宽度等于纸宽()
    {
        var line = TextLayout.ThreeCols("小炒肉", "1", "28.00", 32);

        Assert.Equal(32, TextLayout.Width(line));
        Assert.Contains("小炒肉", line, StringComparison.Ordinal);
        Assert.EndsWith("28.00", line, StringComparison.Ordinal);
    }

    [Fact]
    public void 三列排版长菜名会被截断()
    {
        // 32 列下：数量 5 + 金额 10 = 15，菜名只剩 17 列
        var line = TextLayout.ThreeCols("蒜蓉小龙虾（大份）", "1", "128.00", 32);

        Assert.Equal(32, TextLayout.Width(line));
        Assert.DoesNotContain("）", line, StringComparison.Ordinal);
    }

    [Fact]
    public void 居中靠左偏且在行尾不补空格()
    {
        // 文本版小票不该在行尾留一堆空格；左侧偏移取 (纸宽-显示宽度)/2 向下取整
        // "中点" 宽 4，纸宽 9 → 左移 (9-4)/2 = 2
        Assert.Equal("  中点", TextLayout.CenterLeft("中点", 9));

        // "a" 宽 1，纸宽 7 → 左移 (7-1)/2 = 3
        Assert.Equal("   a", TextLayout.CenterLeft("a", 7));

        // 宽度超出纸宽时不缩进，也不截断（文本版交给打印层处理）
        Assert.Equal("很长的内容", TextLayout.CenterLeft("很长的内容", 4));
    }

    [Fact]
    public void 分隔线长度等于纸宽()
    {
        Assert.Equal(32, TextLayout.Divider(32).Length);
        Assert.Equal(48, TextLayout.Divider(48, '=').Length);
        Assert.All(TextLayout.Divider(10, '='), ch => Assert.Equal('=', ch));
    }

    [Fact]
    public void 拆行兼容CRLF()
    {
        Assert.Equal(["a", "b"], TextLayout.SplitLines("a\r\nb"));
        Assert.Equal(["a", "b"], TextLayout.SplitLines("a\nb"));
    }
}

/// <summary>
/// ESC/POS 字节构造。这里每一条都对应实机上的一种表现，错了只有真机才发现。
/// </summary>
public class EscPosBuilderTests
{
    [Fact]
    public void 构造时就写入初始化与汉字模式()
    {
        var buffer = new EscPosBuilder().Build();

        // ESC @ 初始化 + FS & 汉字模式
        Assert.Equal(new byte[] { 0x1b, 0x40, 0x1c, 0x26 }, buffer);
    }

    [Fact]
    public void 加粗与字号在行尾会复位()
    {
        var buffer = new EscPosBuilder(32).Text("标题", TextAlign.Center, size: 0x11, boldOn: true).Build();

        var text = Encoding.ASCII.GetString(buffer, 0, Math.Min(buffer.Length, 64));
        Assert.Contains("\u001b\u0045\u0001", text, StringComparison.Ordinal);  // ESC E 1 加粗开
        Assert.Contains("\u0045\u0000", text, StringComparison.Ordinal);        // ESC E 0 加粗关
        Assert.Contains("\u001d\u0021\u0011", text, StringComparison.Ordinal);  // GS ! 0x11 双倍
        Assert.Contains("\u001d\u0021\u0000", text, StringComparison.Ordinal);  // GS ! 0 复位
    }

    [Fact]
    public void 不加粗不放大时不写多余指令()
    {
        var buffer = new EscPosBuilder(32).Text("普通").Build();
        var ascii = Encoding.ASCII.GetString(buffer);

        Assert.DoesNotContain("\u001b\u0045", ascii, StringComparison.Ordinal);  // 无 ESC E
        Assert.DoesNotContain("\u001d\u0021", ascii, StringComparison.Ordinal);  // 无 GS !
    }

    [Fact]
    public void 中文按GB18030编码而不是UTF8()
    {
        var buffer = new EscPosBuilder(32).Text("中").Build();

        // GB18030 的"中"是 D6 D0；UTF-8 会是 E4 B8 AD
        Assert.Contains((byte)0xd6, buffer);
        Assert.Contains((byte)0xd0, buffer);
        Assert.DoesNotContain((byte)0xe4, buffer);
    }

    [Fact]
    public void 四字节字符也能正确编码()
    {
        var buffer = new EscPosBuilder(32).Text("▶").Build();

        // 完整 GB18030 编出来是 81 37 9C 34（GBK 会退化成 3F）
        Assert.Equal(new byte[] { 0x81, 0x37, 0x9c, 0x34 }, buffer[^5..^1]);
    }

    [Fact]
    public void 切纸全切与半切指令不同()
    {
        var full = new EscPosBuilder().Cut(0).Build();
        var half = new EscPosBuilder().Cut(1).Build();

        Assert.Equal(new byte[] { 0x1d, 0x56, 0x41, 0x00 }, full[^4..]);
        Assert.Equal(new byte[] { 0x1d, 0x56, 0x42, 0x00 }, half[^4..]);
    }

    [Fact]
    public void 走纸行数被限制在一到八行()
    {
        Assert.Equal(1, new EscPosBuilder().Blank(0).Build()[^1..].Count(b => b == 0x0a));
        Assert.Equal(8, new EscPosBuilder().Blank(99).Build()[^8..].Count(b => b == 0x0a));
    }

    [Fact]
    public void 条码带Function2前缀()
    {
        var buffer = new EscPosBuilder().Barcode("Y20261031-0001", height: 50).Build();

        // 条码数据必须以 {B 开头，否则多数热敏机会静默跳过
        var index = Array.IndexOf(buffer, (byte)'{');
        Assert.True(index > 0, "应包含条码数据");
        Assert.Equal((byte)'B', buffer[index + 1]);
    }

    [Fact]
    public void 条码为空时不写指令()
    {
        var withEmpty = new EscPosBuilder().Barcode(null).Build();
        var baseline = new EscPosBuilder().Build();

        Assert.Equal(baseline, withEmpty);
    }

    [Fact]
    public void 条码剔除非ASCII字符()
    {
        var buffer = new EscPosBuilder().Barcode("Y2026桌号", height: 50).Build();

        // 中文被剔除，只剩 ASCII
        var index = Array.IndexOf(buffer, (byte)'{');
        var length = buffer[index - 1];
        var data = Encoding.ASCII.GetString(buffer, index, length);
        Assert.Equal("{BY2026", data);
    }

    [Fact]
    public void 钱箱两种脚位指令不同()
    {
        var pin2 = new EscPosBuilder().OpenDrawer(0).Build();
        var pin5 = new EscPosBuilder().OpenDrawer(1).Build();

        Assert.Equal(new byte[] { 0x1b, 0x70, 0x00, 0x19, 0xfa }, pin2[^5..]);
        Assert.Equal(new byte[] { 0x1b, 0x70, 0x01, 0x19, 0xfa }, pin5[^5..]);
    }
}

/// <summary>
/// 指令清单。没有真机时靠它排查"指令到底发对了没有"。
/// </summary>
public class EscPosTraceTests
{
    [Fact]
    public void 能识别初始化与汉字模式()
    {
        var trace = EscPosTrace.Describe(new EscPosBuilder().Build());

        Assert.Contains(trace, l => l.Contains("初始化打印机", StringComparison.Ordinal));
        Assert.Contains(trace, l => l.Contains("汉字模式", StringComparison.Ordinal));
    }

    [Fact]
    public void 能识别对齐字号与切纸()
    {
        var buffer = new EscPosBuilder(32)
            .Text("标题", TextAlign.Center, size: 0x11, boldOn: true)
            .Cut(1)
            .Build();

        var trace = EscPosTrace.Describe(buffer);

        Assert.Contains(trace, l => l.Contains("对齐 中", StringComparison.Ordinal));
        Assert.Contains(trace, l => l.Contains("字号 0x11", StringComparison.Ordinal));
        Assert.Contains(trace, l => l.Contains("加粗开", StringComparison.Ordinal));
        Assert.Contains(trace, l => l.Contains("加粗关", StringComparison.Ordinal));
        Assert.Contains(trace, l => l.Contains("切纸 半切", StringComparison.Ordinal));
    }

    [Fact]
    public void 连续换行折叠成一条()
    {
        var trace = EscPosTrace.Describe(new EscPosBuilder().Blank(3).Build());

        Assert.Contains(trace, l => l.Contains("换行 ×3", StringComparison.Ordinal));
        // 不应出现三条独立的换行记录
        Assert.DoesNotContain(trace, l => l == "  [换行]");
    }

    [Fact]
    public void 中文文本按GB18030解码回可读内容()
    {
        var trace = EscPosTrace.Describe(new EscPosBuilder(32).Text("小炒肉  ×2").Build());

        Assert.Contains(trace, l => l.Contains("小炒肉  ×2", StringComparison.Ordinal));
    }

    [Fact]
    public void 能识别条码指令与数据长度()
    {
        var trace = EscPosTrace.Describe(new EscPosBuilder().Barcode("Y20261031-0001", height: 50).Build());

        Assert.Contains(trace, l => l.Contains("条码 Code128", StringComparison.Ordinal));
        // 数据长度 = "{B" 前缀 2 + 单号 "Y20261031-0001" 14 = 16
        Assert.Contains(trace, l => l.Contains("数据长度 16", StringComparison.Ordinal));
    }
}

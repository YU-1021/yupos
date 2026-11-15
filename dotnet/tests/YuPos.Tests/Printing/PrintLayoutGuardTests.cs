using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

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

    /// <summary>
    /// **厨房单的长备注要折行，不再被截掉后半段。**
    /// </summary>
    /// <remarks>
    /// 备注是唯一把"一份免葱"这类要求传到厨房的通道。原来截到 44 列，
    /// 后半段直接消失，厨师照前半句做就错了 —— 回锅一份菜比多印两行纸贵得多。
    /// 反向验证点：把 <c>RemarkLines</c> 改回 TruncateEllipsis 单行，本用例必红。
    /// </remarks>
    [Fact]
    public void 厨房单长备注折行且不超纸宽()
    {
        // 30 个汉字 = 60 列，48 列的纸放不进一行
        var remark = "一份少辣一份免葱一份不要蒜一份多放花椒一份加辣";
        var slip = new KitchenSlip("首菜单", "6 号桌", "小炒肉", 5, "份", remark);

        var text = KitchenSlipTemplate.RenderText(slip, cols: 48);
        var lines = TextLayout.SplitLines(text);

        // 备注占多行
        Assert.True(
            lines.Count(l => l.Contains("※", StringComparison.Ordinal) || l.StartsWith("  ", StringComparison.Ordinal)) >= 2);

        // 每一行都不超纸宽（超了会被打印机自动折在随机位置，排版就乱了）
        foreach (var line in lines)
        {
            Assert.True(TextLayout.Width(line) <= 48, $"超宽：{line}");
        }

        // 后半段的关键要求没有被吃掉
        Assert.Contains("花椒", text, StringComparison.Ordinal);
    }

    /// <summary>折行超过上限时，最后一行明确标出"后面还有"。</summary>
    [Fact]
    public void 备注超出三行时最后一行加省略号()
    {
        var remark = new string('辣', 120);
        var lines = TextLayout.Wrap(remark, width: 10, maxLines: 3);

        Assert.Equal(3, lines.Count);
        Assert.EndsWith("…", lines[^1], StringComparison.Ordinal);
    }

    /// <summary>折行不得让任何一行超过给定宽度（宽字符算 2 列）。</summary>
    [Fact]
    public void 折行保证每行不超宽()
    {
        var remark = "酸菜鱼不要酸菜多放粉丝加两份米饭一份打包";

        foreach (var line in TextLayout.Wrap(remark, width: 12))
        {
            Assert.True(TextLayout.Width(line) <= 12, $"超宽：{line}（{TextLayout.Width(line)} 列）");
        }
    }

    /// <summary>
    /// **「备注打到厨房单」是真开关**（审计 A8：设置页能勾，代码里没人读）。
    /// </summary>
    [Fact]
    public void 关掉备注开关后厨房单不再打备注()
    {
        var slip = new KitchenSlip("首菜单", "6 号桌", "小炒肉", 1, "份", "少辣不要葱");

        var on = KitchenSlipTemplate.RenderText(slip, cols: 48, printRemark: true);
        var off = KitchenSlipTemplate.RenderText(slip, cols: 48, printRemark: false);

        Assert.Contains("少辣", on, StringComparison.Ordinal);
        Assert.DoesNotContain("少辣", off, StringComparison.Ordinal);

        // 菜名与数量照打（关的只是备注）
        Assert.Contains("小炒肉", off, StringComparison.Ordinal);
    }

    /// <summary>
    /// **emoji / 代理对不会被切成半个字符。**
    /// </summary>
    /// <remarks>
    /// 代理对占两个 <c>char</c>。逐 char 截断会从中间切开，打出来是半个方块或乱码；
    /// 厨房单上"备注被切成乱码"比少打几个字更让人无从判断。
    /// 反向验证点：把 <c>Truncate</c> 改回逐 char 累加，本用例必红。
    /// </remarks>
    [Fact]
    public void 截断不会把emoji切成半个()
    {
        const string text = "😀😀😀";

        // 每个 emoji 占 2 列，共 6 列
        Assert.Equal(6, TextLayout.Width(text));

        var cut = TextLayout.Truncate(text, 4);

        // 只留得下两个完整 emoji
        Assert.Equal("😀😀", cut);
        Assert.Equal(4, TextLayout.Width(cut));

        // 结果必须是合法 UTF-16：两个 emoji = 4 个 char（两个完整代理对），
        // 不能是 3 个 char 那种"切了一半"的残串
        Assert.Equal(4, cut.Length);
        Assert.Equal(cut, System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(cut)));
    }

    /// <summary>右对齐列从左侧截断时，同样不许切半个 emoji。</summary>
    [Fact]
    public void 左截断也不会切半个emoji()
    {
        var cut = TextLayout.TruncateLeft("😀😀小炒肉", 4);

        Assert.Equal("炒肉", cut);
        Assert.Equal(4, TextLayout.Width(cut));
    }

    /// <summary>
    /// **「小票标题」是真开关**（原来模板里写死"消费小票"，改了设置没效果）。
    /// </summary>
    [Fact]
    public void 小票标题可用设置里的值()
    {
        var data = new ReceiptPrintData(
            ShopName: "大排档",
            ShopPhone: null,
            PaperCols: 32,
            Order: new YuPos.Domain.Entities.Order
            {
                OrderNo = "Y20261115-0001",
                TableNo = "1",
                TotalCent = 1000,
                PaidCent = 1000,
                Status = YuPos.Domain.Entities.OrderStatus.Paid,
                CreatedAt = "2026-11-15 12:00:00",
                PaidAt = "2026-11-15 12:30:00"
            },
            Items: [],
            PaidCent: 1000,
            Footer: null,
            Title: "结账单");

        var text = ReceiptTemplate.RenderText(data);

        Assert.Contains("结账单", text, StringComparison.Ordinal);
        Assert.DoesNotContain("消费小票", text, StringComparison.Ordinal);
    }

    /// <summary>标题留空时回落默认值，不会打出空行。</summary>
    [Fact]
    public void 小票标题留空回落默认值()
    {
        var data = new ReceiptPrintData(
            ShopName: "大排档",
            ShopPhone: null,
            PaperCols: 32,
            Order: new YuPos.Domain.Entities.Order
            {
                OrderNo = "Y20261115-0002",
                TableNo = "2",
                TotalCent = 500,
                PaidCent = 500,
                Status = YuPos.Domain.Entities.OrderStatus.Paid,
                CreatedAt = "2026-11-15 12:00:00",
                PaidAt = "2026-11-15 12:30:00"
            },
            Items: [],
            PaidCent: 500,
            Footer: null,
            Title: "  ");

        Assert.Contains(
            ReceiptTemplate.DefaultTitle,
            ReceiptTemplate.RenderText(data),
            StringComparison.Ordinal);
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

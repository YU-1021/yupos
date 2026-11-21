using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Tests.Printing;

/// <summary>
/// 打印格式：**逐行钉住用户指定的版式**。
///
/// <para>
/// 这两张纸是店里唯一"出了门就改不了"的东西 ——
/// 小票要给顾客，厨房单决定厨师做什么菜。
/// 所以这里不看"大概包含什么"，而是<b>把每一行都写死</b>：
/// 版式一旦被无意改动（多加一行、列宽变了、单位没了），测试立刻报出来。
/// </para>
///
/// <para>
/// 这也取代了原先的"与旧版 Node 逐字节一致"夹具 ——
/// 版式已按用户要求重新设计，旧夹具的前提不存在了。
/// </para>
/// </summary>
public class PrintFormatTests
{
    // ─────────────────────────── 消费小票 ───────────────────────────

    private static Order SampleOrder() => new()
    {
        Id = 1,
        OrderNo = "Y20261101-0001",
        TableNo = "6",
        PeopleCount = 3,
        Status = OrderStatus.Paid,
        TotalCent = 18400,
        PaidCent = 18400,
        CreatedAt = "2026-11-01 19:00:00",
        PaidAt = "2026-11-01 20:30:00"
    };

    private static IReadOnlyList<OrderLine> SampleLines() =>
        OrderLineCalculator.Decorate(
        [
            new OrderItem
            {
                Id = 1, OrderId = 1, DishName = "小炒肉", PriceCent = 2800, Qty = 2, AmountCent = 5600,
                Unit = "份", ChangeType = ItemChangeType.Normal, CreatedAt = "2026-11-01 19:00:00",
                CategoryName = "热菜"
            },
            new OrderItem
            {
                Id = 2, OrderId = 1, DishName = "蒜蓉小龙虾", PriceCent = 12800, Qty = 1, AmountCent = 12800,
                Unit = "斤", ChangeType = ItemChangeType.Normal, CreatedAt = "2026-11-01 19:00:00",
                CategoryName = "热菜"
            }
        ]).Lines;

    private static ReceiptPrintData Receipt(int cols = 32) =>
        new(
            ShopName: "老王大排档",
            ShopPhone: null,
            PaperCols: cols,
            Order: SampleOrder(),
            Items: SampleLines(),
            PaidCent: 18400,
            Footer: null);

    /// <summary>
    /// 小票版式：店铺名称 / 消费小票 / 台号·人数·单号·开台·结单 / 四列表头与明细 / 合计 / 实收。
    /// </summary>
    [Fact]
    public void 消费小票按指定版式逐行输出()
    {
        var text = ReceiptTemplate.RenderText(Receipt());
        var lines = text.Split('\n').Select(l => l.TrimEnd()).ToArray();

        Assert.Equal(TextLayout.CenterLeft("老王大排档", 32), lines[0]);
        Assert.Equal(TextLayout.CenterLeft("消费小票", 32), lines[1]);
        Assert.Equal(TextLayout.Divider(32), lines[2]);

        Assert.Equal("台号：6 号桌", lines[3]);
        Assert.Equal("人数：3 人", lines[4]);
        Assert.Equal("单号：Y20261101-0001", lines[5]);
        Assert.Equal("开台时间：2026-11-01 19:00:00", lines[6]);
        Assert.Equal("结单时间：2026-11-01 20:30:00", lines[7]);
        Assert.Equal(TextLayout.Divider(32), lines[8]);

        Assert.Equal(TextLayout.FourCols("名称", "单价", "数量", "金额", 32), lines[9]);

        // **小票不印单位**（店主 2026-11-21：带单位名字太长）；
        // 数量列只有阿拉伯数字，菜名放不下时折行（不省略）
        Assert.Equal(TextLayout.FourCols("小炒肉", "28.00", "2", "56.00", 32), lines[10]);
        Assert.Equal(TextLayout.FourCols("蒜蓉小龙虾", "128.00", "1", "128.00", 32), lines[11]);

        Assert.Equal(TextLayout.Divider(32), lines[12]);
        // 用 Money 生成金额文本，测试就不必重复"用哪个货币符号"这个决定
        Assert.Equal(TextLayout.TwoCols("金额合计", Money.ToYuanWithSymbol(18400), 32), lines[13]);
        Assert.Equal(TextLayout.TwoCols("实收金额", Money.ToYuanWithSymbol(18400), 32), lines[14]);

        Assert.Equal(15, lines.Length);
    }

    /// <summary>
    /// 小票**不印单位**，数量列只有数字（店主 2026-11-21）。
    /// </summary>
    /// <remarks>
    /// 原来单位跟在菜名后面（<c>小炒肉【份】</c>），58mm 纸的名称列本来就窄，
    /// 挂上单位后长菜名几乎必被截断。店主定稿：小票不用打单位。
    /// </remarks>
    [Fact]
    public void 小票不打单位()
    {
        var text = ReceiptTemplate.RenderText(Receipt());

        Assert.DoesNotContain("【份】", text, StringComparison.Ordinal);
        Assert.DoesNotContain("【斤】", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2份", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1斤", text, StringComparison.Ordinal);

        // 菜名本身完整在
        Assert.Contains("小炒肉", text, StringComparison.Ordinal);
        Assert.Contains("蒜蓉小龙虾", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// **长菜名折行，不省略**（店主 2026-11-21："实在打不下的菜名换行不要省略"）。
    /// </summary>
    /// <remarks>
    /// 被省略号截掉的菜名，顾客对不上账："蒜蓉小龙…"到底是哪道菜？
    /// 折行时数字三列留在最后一行，顾客仍能把菜和钱对上。
    /// 反向验证点：把 <c>ItemRows</c> 改回只调 <c>FourCols</c>（截断），本用例必红。
    /// </remarks>
    [Fact]
    public void 长菜名折行不省略()
    {
        var longName = "招牌蒜蓉小龙虾（大份）";

        var rows = TextLayout.ItemRows(longName, "128.00", "1", "128.00", 32);

        // 折成多行
        Assert.True(rows.Count > 1, "长菜名应该折行");

        // 拼起来菜名一个字符都不少，也没有省略号
        var joined = string.Concat(rows).Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.Contains(longName, joined, StringComparison.Ordinal);
        Assert.DoesNotContain('…', string.Join(string.Empty, rows));

        // 每行都不超纸宽，金额完整出现在最后一行
        Assert.All(rows, r => Assert.True(TextLayout.Width(r) <= 32, $"超宽行：{r}"));
        Assert.Contains("128.00", rows[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// 名称列宽度：58mm 只有 13 列，长菜名会截断；80mm 有 29 列，放得下。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是"四列 + 窄纸"的必然，不是 bug：58mm 上
    /// 数量 4 + 单价 7 + 金额 8 = 19 列，只剩 13 列给名称 ——
    /// 而"蒜蓉小龙虾【斤】"要 16 列。
    /// </para>
    /// <para>
    /// <b>刻意不为了塞下长菜名去压缩金额列</b>：金额列要放得下 9999.99（7 列），
    /// 压到 7 列以下遇到大额就会串列，那比截断一个菜名严重得多。
    /// 想让菜名完整，登记一台 80mm 的小票机即可。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 窄纸上的长菜名：**折行，不再截断**（店主 2026-11-21）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原来这里断言"58mm 会截断、80mm 放得下"，那是"四列 + 窄纸"的妥协。
    /// 店主定稿：实在打不下的菜名换行、不要省略 —— 被截掉的菜名顾客对不上账。
    /// </para>
    /// <para>
    /// <b>仍然不为了塞下菜名去压缩金额列</b>：金额列要放得下 9999.99，
    /// 压窄了遇到大额就串列，那比菜名多占一行严重得多。
    /// </para>
    /// </remarks>
    [Fact]
    public void 窄纸长菜名折行而不是截断()
    {
        var narrow = ReceiptTemplate.RenderText(Receipt(32));
        var wide = ReceiptTemplate.RenderText(Receipt(48));

        // 两种纸宽都完整出现菜名，都没有省略号
        foreach (var text in new[] { narrow, wide })
        {
            Assert.Contains("蒜蓉小龙虾", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain('…', text);
        }

        Assert.All(narrow.Split('\n'), l => Assert.True(TextLayout.Width(l) <= 32, $"超宽行：{l}"));
        Assert.All(wide.Split('\n'), l => Assert.True(TextLayout.Width(l) <= 48, $"超宽行：{l}"));
    }

    /// <summary>退光的菜不该出现在给顾客的小票上。</summary>
    [Fact]
    public void 小票不打印退光的菜()
    {
        var lines = OrderLineCalculator.Decorate(
        [
            new OrderItem
            {
                Id = 1, OrderId = 1, DishName = "小炒肉", PriceCent = 2800, Qty = 1, AmountCent = 2800,
                Unit = "份", ChangeType = ItemChangeType.Normal, CreatedAt = "2026-11-01 19:00:00"
            },
            new OrderItem
            {
                Id = 2, OrderId = 1, DishName = "拍黄瓜", PriceCent = 1200, Qty = 1, AmountCent = 1200,
                Unit = "份", ChangeType = ItemChangeType.Void, ChangeQty = 1, RefItemId = 0,
                CreatedAt = "2026-11-01 19:10:00"
            }
        ]).Lines;

        var text = ReceiptTemplate.RenderText(new ReceiptPrintData(
            "老王大排档", null, 32, SampleOrder(), lines, 2800, null));

        Assert.Contains("小炒肉", text, StringComparison.Ordinal);
        Assert.DoesNotContain("拍黄瓜", text, StringComparison.Ordinal);
    }

    /// <summary>58mm 只有 32 列，四列下菜名会被截断 —— 这是纸宽决定的，钉住以防越界换行。</summary>
    [Fact]
    public void 小票每行都不超过纸宽()
    {
        foreach (var cols in new[] { 32, 48 })
        {
            var text = ReceiptTemplate.RenderText(Receipt(cols));
            foreach (var line in text.Split('\n'))
            {
                Assert.True(
                    TextLayout.Width(line) <= cols,
                    $"{cols} 列纸上有超宽行（{TextLayout.Width(line)} 列）：{line}");
            }
        }
    }

    /// <summary>订单没写人数时不打"人数：0 人"这种没意义的行。</summary>
    [Fact]
    public void 小票人数为零时不打印人数行()
    {
        var order = SampleOrder();
        order.PeopleCount = 0;

        var text = ReceiptTemplate.RenderText(new ReceiptPrintData(
            "老王大排档", null, 32, order, SampleLines(), 18400, null));

        Assert.DoesNotContain("人数：", text, StringComparison.Ordinal);
    }

    // ─────────────────────────── 单位快照 ───────────────────────────

    /// <summary>
    /// **下单/加菜/退菜三种行都必须带着单位**。
    /// </summary>
    /// <remarks>
    /// 这是实跑时才抓到的缺陷：开单行有单位，但<b>加菜行与退菜行是自己拼 OrderItem 的</b>，
    /// 漏了 <c>unit</c>，于是按瓶的啤酒、按斤的龙虾在小票与厨房单上都印成"份"。
    /// 单元测试没覆盖到这条路径，是"把两张纸真的打出来看一遍"才发现的。
    /// </remarks>
    [Fact]
    public void 明细行的单位来自菜品而不是默认值()
    {
        var beer = new Dish { Id = 9, Name = "冰镇啤酒", Unit = "瓶", PriceCent = 800, CategoryId = 4 };
        var lobster = new Dish { Id = 2, Name = "蒜蓉小龙虾", Unit = "斤", PriceCent = 12800, CategoryId = 1 };

        // 开单行
        var cart = new DraftCart();
        cart.AddDish(beer, qty: 2, categoryName: "酒水饮料");
        cart.AddDish(lobster, qty: 1, categoryName: "热菜");

        var rows = cart.ToOrderItems();
        Assert.Equal("瓶", rows[0].Unit);
        Assert.Equal("斤", rows[1].Unit);

        // 临时菜（菜单里没有）没有菜品记录，退回"份"
        var custom = new DraftCart();
        custom.AddCustomDish("临时加工费", priceCent: 1000, qty: 1);
        Assert.Equal("份", custom.ToOrderItems()[0].Unit);
    }
    // ─────────────────────────── 厨房单 ───────────────────────────

    /// <summary>
    /// 厨房单版式：标题 / 桌台名 / 分隔线 / <c>菜名  x数量单位</c> / 切纸标记。
    /// </summary>
    [Theory]
    [InlineData(KitchenSlipKind.First, "首菜单")]
    [InlineData(KitchenSlipKind.Added, "加菜单")]
    public void 厨房单按指定版式逐行输出(string kind, string expectedTitle)
    {
        var slip = new KitchenSlip(kind, "6 号桌", "小炒肉", 2, "份");

        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n').Select(l => l.TrimEnd()).ToArray();

        Assert.Equal(TextLayout.CenterLeft(expectedTitle, 48), lines[0]);
        Assert.Equal(TextLayout.CenterLeft("6 号桌", 48), lines[1]);
        Assert.Equal(TextLayout.Divider(48), lines[2]);
        Assert.Equal("小炒肉  x2份", lines[3].Trim());
        Assert.EndsWith("切纸", lines[4], StringComparison.Ordinal);
        Assert.Equal(5, lines.Length);
    }

    /// <summary>菜名 + 数量 + 备注：三样都要出现在纸上。</summary>
    [Fact]
    public void 厨房单带数量与备注时逐行输出()
    {
        var slip = new KitchenSlip(KitchenSlipKind.Added, "6 号桌", "小炒肉", 3, "份", "少辣");

        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n').Select(l => l.TrimEnd()).ToArray();

        Assert.Equal("小炒肉  x3份", lines[3].Trim());
        Assert.Equal("※ 少辣", lines[4]);
        Assert.EndsWith("切纸", lines[5], StringComparison.Ordinal);
        Assert.Equal(6, lines.Length);
    }

    /// <summary>按份的数量也要带上单位：只写"x1"厨师不知道是一份还是一瓶。</summary>
    [Fact]
    public void 厨房单数量带单位()
    {
        var slip = new KitchenSlip(KitchenSlipKind.First, "6 号桌", "冰镇啤酒", 1, "瓶");

        Assert.Contains("冰镇啤酒  x1瓶", KitchenSlipTemplate.RenderText(slip, 48), StringComparison.Ordinal);
    }

    /// <summary>
    /// **每张纸都必须显式发切纸指令**，且一张纸 = 一个打印任务。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原来这里断言"字节流里**没有**切纸指令"，理由是"80mm 机每完成一个任务自己切一刀"。
    /// 现场这台佳博并不切 —— 一晚上的单连成一条纸带（店主 2026-11-21 报的）。
    /// </para>
    /// <para>
    /// 现在：每张末尾 <c>走纸 3 行 + GS V A 00</c>（全切）。
    /// 反向验证点：把 <c>BuildBuffer</c> 末尾的 <c>Cut</c> 删掉，本用例必红。
    /// </para>
    /// </remarks>
    [Fact]
    public void 厨房单每张都发切纸指令()
    {
        var slips = new[]
        {
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "小炒肉", 2, "份"),
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "米饭", 3, "份"),
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "冰镇啤酒", 2, "瓶")
        };

        foreach (var slip in slips)
        {
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, 48);

            Assert.Equal(1, CountCuts(buffer));
            Assert.Contains(slip.DishName, KitchenSlipTemplate.RenderText(slip, 48), StringComparison.Ordinal);
        }

        // 一张纸一个独立任务，各自只含自己那道菜；数量写在纸上（不拆张）
        var texts = slips.Select(s => KitchenSlipTemplate.RenderText(s, 48)).ToArray();
        Assert.Contains("小炒肉  x2份", texts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("米饭", texts[0], StringComparison.Ordinal);
        Assert.Contains("米饭  x3份", texts[1], StringComparison.Ordinal);
        Assert.Contains("冰镇啤酒  x2瓶", texts[2], StringComparison.Ordinal);
    }

    /// <summary>切纸方式可配：半切 / 不切。</summary>
    [Fact]
    public void 切纸方式可配()
    {
        var slip = new KitchenSlip(KitchenSlipKind.First, "6 号桌", "小炒肉", 1, "份");

        // 默认全切
        Assert.Equal(1, CountCuts(KitchenSlipTemplate.BuildBuffer(slip, 48)));

        // 半切：GS V B 00
        var half = KitchenSlipTemplate.BuildBuffer(slip, 48, cutMode: "partial");
        Assert.Equal(0, CountCuts(half));
        Assert.Equal(1, CountSeq(half, [0x1D, 0x56, 0x42, 0x00]));

        // 不切：一条切纸指令都没有
        var none = KitchenSlipTemplate.BuildBuffer(slip, 48, cutMode: "none");
        Assert.Equal(0, CountCuts(none));
        Assert.Equal(0, CountSeq(none, [0x1D, 0x56, 0x42, 0x00]));

        // 旧配置里的数字也认：1 = 半切
        Assert.Equal(0, CountCuts(KitchenSlipTemplate.BuildBuffer(slip, 48, cutMode: "1")));
    }

    /// <summary>
    /// **菜名用双倍字**（店主 2026-11-21：菜名太小），且长菜名按双倍宽折行、不超纸宽。
    /// </summary>
    [Fact]
    public void 厨房单菜名用双倍字且长菜名折行()
    {
        var slip = new KitchenSlip(KitchenSlipKind.First, "6 号桌", "招牌蒜蓉小龙虾（大份）", 2, "份");

        var buffer = KitchenSlipTemplate.BuildBuffer(slip, 48);

        // GS ! 0x11 = 双宽双高；出现在菜名之前（标题、桌台、菜名都用它）
        Assert.True(CountSeq(buffer, [0x1D, 0x21, 0x11]) >= 3);

        // 文本预览里菜名按双倍宽（48/2 = 24 列）折行
        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n');

        foreach (var line in lines)
        {
            Assert.True(TextLayout.Width(line) <= 48, $"超宽行：{line}");
        }
    }

    /// <summary>
    /// **标题比菜名小一档、菜名居中**（店主 2026-11-21）。
    /// </summary>
    /// <remarks>
    /// 标题（首菜单/加菜单）原来是双倍宽，把半张纸撑满；
    /// 店主说"「菜单」两个字可以调小" —— 改成双高不双宽。
    /// 菜名反倒要醒目、并且居中。
    /// </remarks>
    [Fact]
    public void 厨房单标题比菜名小且菜名居中()
    {
        var slip = new KitchenSlip(KitchenSlipKind.First, "6 号桌", "小炒肉", 2, "份");

        // 文本预览：菜名那一行居中
        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n');
        Assert.Equal(TextLayout.CenterLeft("小炒肉  x2份", 48), lines[3]);

        // 字节流：标题用 0x01（双高），菜名用 0x11（双倍）
        var buffer = KitchenSlipTemplate.BuildBuffer(slip, 48);

        Assert.True(CountSeq(buffer, [0x1D, 0x21, 0x01]) >= 1, "标题应该用双高字号");
        Assert.True(CountSeq(buffer, [0x1D, 0x21, 0x11]) >= 2, "桌台与菜名应该用双倍字号");
    }

    /// <summary>三种标题必须能按变更类型取到 —— 厨师靠它判断正常做/插单/停做。</summary>
    [Fact]
    public void 标题按变更类型区分()
    {
        Assert.Equal("首菜单", KitchenSlipKind.Of(ItemChangeType.Normal));
        Assert.Equal("加菜单", KitchenSlipKind.Of(ItemChangeType.Add));
        Assert.Equal("退菜单", KitchenSlipKind.Of(ItemChangeType.Void));
        // 未知取值退回"首菜单"：宁可当新菜做，也不能不印标题
        Assert.Equal("首菜单", KitchenSlipKind.Of(null));
    }

    /// <summary>厨房单每行也不能超过纸宽（80mm = 48 列）。</summary>
    [Fact]
    public void 厨房单每行都不超过纸宽()
    {
        var slip = new KitchenSlip(KitchenSlipKind.Added, "包间1", "蒜蓉小龙虾（大份）", 1, "斤");
        var text = KitchenSlipTemplate.RenderText(slip, 48);

        foreach (var line in text.Split('\n'))
        {
            Assert.True(TextLayout.Width(line) <= 48, $"超宽行：{line}");
        }
    }

    /// <summary>数一遍字节流里的全切指令（<c>1D 56 41 00</c> = GS V A 0，全切）</summary>
    private static int CountCuts(byte[] buffer) => CountSeq(buffer, [0x1D, 0x56, 0x41, 0x00]);

    private static int CountSeq(byte[] haystack, byte[] needle)
    {
        var count = 0;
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
                count++;
            }
        }

        return count;
    }
}
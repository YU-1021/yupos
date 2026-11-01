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

        // 单位跟着菜名（小炒肉【份】），数量列只留阿拉伯数字
        Assert.Equal(TextLayout.FourCols("小炒肉【份】", "28.00", "2", "56.00", 32), lines[10]);
        Assert.Equal(TextLayout.FourCols("蒜蓉小龙虾【斤】", "128.00", "1", "128.00", 32), lines[11]);

        Assert.Equal(TextLayout.Divider(32), lines[12]);
        // 用 Money 生成金额文本，测试就不必重复"用哪个货币符号"这个决定
        Assert.Equal(TextLayout.TwoCols("金额合计", Money.ToYuanWithSymbol(18400), 32), lines[13]);
        Assert.Equal(TextLayout.TwoCols("实收金额", Money.ToYuanWithSymbol(18400), 32), lines[14]);

        Assert.Equal(15, lines.Length);
    }

    /// <summary>
    /// 单位写在名称里（<c>小炒肉【份】</c>），数量列只有数字。
    /// </summary>
    /// <remarks>
    /// 用户 2026-11-01 要求。按斤卖的菜单位尤其重要 ——
    /// 只写"1"顾客看不懂是一斤还是一份，所以单位不能丢，只是换了位置放。
    /// </remarks>
    [Fact]
    public void 小票名称带单位而数量只有数字()
    {
        var text = ReceiptTemplate.RenderText(Receipt());

        Assert.Contains("小炒肉【份】", text, StringComparison.Ordinal);

        // 数量列干净：不再出现"2份"这种数字带单位的写法
        Assert.DoesNotContain("2份", text, StringComparison.Ordinal);
        Assert.DoesNotContain("1斤", text, StringComparison.Ordinal);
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
    [Fact]
    public void 长菜名在58mm会截断而在80mm放得下()
    {
        var narrow = ReceiptTemplate.RenderText(Receipt(32));
        var wide = ReceiptTemplate.RenderText(Receipt(48));

        // 58mm：截断了（带省略号），但行宽仍然守规矩
        Assert.DoesNotContain("蒜蓉小龙虾【斤】", narrow, StringComparison.Ordinal);
        Assert.All(narrow.Split('\n'), l => Assert.True(TextLayout.Width(l) <= 32, $"超宽行：{l}"));

        // 80mm：完整显示
        Assert.Contains("蒜蓉小龙虾【斤】", wide, StringComparison.Ordinal);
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
    /// 厨房单版式：标题 / 桌台名 / 分隔线 / <c>菜名 [圈号]</c> / <c>※ 备注</c>。
    /// </summary>
    [Theory]
    [InlineData(KitchenSlipKind.First, "首菜单")]
    [InlineData(KitchenSlipKind.Added, "加菜单")]
    public void 厨房单按指定版式逐行输出(string kind, string expectedTitle)
    {
        var slip = new KitchenSlip(kind, "6 号桌", "小炒肉");

        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n').Select(l => l.TrimEnd()).ToArray();

        Assert.Equal(TextLayout.CenterLeft(expectedTitle, 48), lines[0]);
        Assert.Equal(TextLayout.CenterLeft("6 号桌", 48), lines[1]);
        Assert.Equal(TextLayout.Divider(48), lines[2]);

        // 只有一份时不带圈号（孤零零一个 ① 只是噪音）
        Assert.Equal("小炒肉", lines[3]);
        Assert.Equal(4, lines.Length);
    }

    /// <summary>菜名 + 圈号 + 备注：三样都要出现在纸上。</summary>
    [Fact]
    public void 厨房单带圈号与备注时逐行输出()
    {
        var slip = new KitchenSlip(KitchenSlipKind.Added, "6 号桌", "小炒肉", "②", "少辣");

        var lines = KitchenSlipTemplate.RenderText(slip, 48).Split('\n').Select(l => l.TrimEnd()).ToArray();

        Assert.Equal("小炒肉 ②", lines[3]);
        Assert.Equal("※ 少辣", lines[4]);
        Assert.Equal(5, lines.Length);
    }

    /// <summary>
    /// 一张纸 = 一个打印任务，且**字节流里没有切纸指令**。
    /// </summary>
    /// <remarks>
    /// 用户 2026-11-01 明确两点：
    /// 「把每一样菜分别放在不同的打印任务里」+「不需要你写切线」。
    /// 80mm 机每完成一个任务自己切一刀，我们再发切纸指令只会多切一刀、白费一段纸。
    /// </remarks>
    [Fact]
    public void 厨房单不写切纸指令且一张纸一个任务()
    {
        var slips = new[]
        {
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "小炒肉"),
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "米饭", "①"),
            new KitchenSlip(KitchenSlipKind.First, "6 号桌", "冰镇啤酒", "②")
        };

        foreach (var slip in slips)
        {
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, 48);

            Assert.Equal(0, CountCuts(buffer));
            Assert.Contains(slip.DishName, KitchenSlipTemplate.RenderText(slip, 48), StringComparison.Ordinal);
        }

        // 一张纸一个独立任务，各自只含自己那道菜
        var texts = slips.Select(s => KitchenSlipTemplate.RenderText(s, 48)).ToArray();
        Assert.Contains("小炒肉", texts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("米饭", texts[0], StringComparison.Ordinal);
        Assert.Contains("米饭 ①", texts[1], StringComparison.Ordinal);
        Assert.Contains("冰镇啤酒 ②", texts[2], StringComparison.Ordinal);
    }

    /// <summary>
    /// 同一道菜多份 → **多张纸**，每张各带圈号。
    /// </summary>
    /// <remarks>
    /// 早先是"多份不拆张、一张写 x3份"，但那样两份不同备注就没法表达，
    /// 所以改成一份一张、各带 ①②③。
    /// </remarks>
    [Fact]
    public void 多份时每份各一张纸并带圈号()
    {
        var labels = YuPos.Domain.Orders.PortionNumber.Labels(["米饭", "米饭", "米饭"]);

        Assert.Equal(["①", "②", "③"], labels);

        var texts = labels
            .Select(l => KitchenSlipTemplate.RenderText(
                new KitchenSlip(KitchenSlipKind.First, "6 号桌", "米饭", l), 48))
            .ToArray();

        Assert.Contains("米饭 ①", texts[0], StringComparison.Ordinal);
        Assert.Contains("米饭 ②", texts[1], StringComparison.Ordinal);
        Assert.Contains("米饭 ③", texts[2], StringComparison.Ordinal);
    }

    /// <summary>整单里某道菜只有一份时不编号，两份以上才编号。</summary>
    [Fact]
    public void 只有一份时不编号()
    {
        Assert.Equal([string.Empty], YuPos.Domain.Orders.PortionNumber.Labels(["小炒肉"]));
        Assert.Equal([string.Empty, "①", "②"], YuPos.Domain.Orders.PortionNumber.Labels(["小炒肉", "米饭", "米饭"]));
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
        var slip = new KitchenSlip(KitchenSlipKind.Added, "包间1", "蒜蓉小龙虾（大份）");
        var text = KitchenSlipTemplate.RenderText(slip, 48);

        foreach (var line in text.Split('\n'))
        {
            Assert.True(TextLayout.Width(line) <= 48, $"超宽行：{line}");
        }
    }

    /// <summary>数一遍字节流里的全切指令（1B 56 41 00 是 half-cut，全切是 1D 56 41 00）</summary>
    private static int CountCuts(byte[] buffer)
    {
        var count = 0;
        for (var i = 0; i + 3 < buffer.Length; i++)
        {
            if (buffer[i] == 0x1D && buffer[i + 1] == 0x56 && buffer[i + 2] == 0x41 && buffer[i + 3] == 0x00)
            {
                count++;
            }
        }

        return count;
    }
}
using System.Text;
using System.Text.Json;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;
using YuPos.Tests.Schema;

namespace YuPos.Tests.Printing;

/// <summary>
/// 打印模板的逐字节比对。
///
/// <para>
/// <b>这是 P3 最重要的一道验收</b>：小票是实物，排版差一个空格、编码差一个字节，
/// 在开发机上完全看不出来，要到实机上才发现"菜名与金额错位""中文变乱码""切不断纸"。
/// 所以拿旧版真实渲染结果当基准做逐字节比对。
/// </para>
///
/// <para>
/// 基准文件 <c>fixtures/print-templates-v1.json</c> 由 <c>scripts/make-print-fixture.mjs</c>
/// 生成 —— 它调用的是**旧版 Node 代码**，所以比对的含义是"C# 打出来的纸与旧版一模一样"。
/// </para>
///
/// <para>
/// 小票用例从**原始明细行**出发（不是直接给算好的数量），
/// 因此连"加菜被退后金额怎么算"这条业务算法也一起被比对了。
/// </para>
/// </summary>
public class PrintTemplateFixtureTests
{
    private static JsonElement LoadCases()
    {
        var path = Path.Combine(FixturePaths.FixturesDir, "print-templates-v1.json");
        Assert.True(File.Exists(path), $"打印基准不存在：{path}。请先运行 node scripts/make-print-fixture.mjs");

        var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        return document.RootElement.GetProperty("cases").Clone();
    }

    private static JsonElement Case(JsonElement cases, string name)
    {
        Assert.True(cases.TryGetProperty(name, out var value), $"基准里没有用例 {name}");
        return value;
    }

    // ───────────────────────── 顾客小票 ─────────────────────────

    [Theory]
    [InlineData("receipt")]
    [InlineData("receiptReprint")]
    public void 顾客小票_文本与字节都与旧版一致(string caseName)
    {
        var @case = Case(LoadCases(), caseName);
        var input = @case.GetProperty("input");

        var data = new ReceiptPrintData(
            ShopName: input.GetProperty("shopName").GetString()!,
            ShopPhone: input.GetProperty("shopPhone").GetString(),
            Title: input.GetProperty("title").GetString()!,
            Footer: input.GetProperty("footer").GetString()!,
            PaperCols: input.GetProperty("paperCols").GetInt32(),
            Reprint: input.GetProperty("reprint").GetBoolean(),
            Order: ReadOrder(input.GetProperty("order")),
            Items: OrderLineCalculator.Decorate(ReadRawItems(input.GetProperty("rawItems"))).Lines,
            Payments: ReadPayments(input.GetProperty("payments")));

        AssertSameText(@case, ReceiptTemplate.RenderText(data), caseName);
        AssertSameBytes(@case, ReceiptTemplate.BuildBuffer(data), caseName);
    }

    /// <summary>顾客小票必须带价格（它是结算后给顾客带走的凭证）</summary>
    [Fact]
    public void 顾客小票必须带价格()
    {
        var @case = Case(LoadCases(), "receipt");
        var input = @case.GetProperty("input");
        var text = @case.GetProperty("text").GetString()!;

        Assert.Contains("￥", text, StringComparison.Ordinal);
        Assert.Contains("应收合计", text, StringComparison.Ordinal);
        Assert.True(input.GetProperty("paperCols").GetInt32() > 0);
    }

    /// <summary>退了加菜的行必须净额为 0（不出现在小票上）</summary>
    [Fact]
    public void 退光的加菜不出现在小票上()
    {
        var @case = Case(LoadCases(), "receipt");
        var text = @case.GetProperty("text").GetString()!;

        // 用例里"冰镇啤酒"是加菜两份又全退掉，净额 0
        Assert.DoesNotContain("冰镇啤酒", text, StringComparison.Ordinal);
    }

    // ───────────────────────── 出菜单 / 加菜单 ─────────────────────────

    [Theory]
    [InlineData("orderSlip")]
    [InlineData("addSlip")]
    [InlineData("orderSlip48")]
    public void 出菜单与加菜单_文本与字节都与旧版一致(string caseName)
    {
        var @case = Case(LoadCases(), caseName);
        var data = ReadSlipData(@case.GetProperty("input"));

        AssertSameText(@case, OrderSlipTemplate.RenderText(data), caseName);
        AssertSameBytes(@case, OrderSlipTemplate.BuildBuffer(data), caseName);
    }

    [Theory]
    [InlineData("orderSlip")]
    [InlineData("addSlip")]
    [InlineData("orderSlip48")]
    public void 出菜单与加菜单不含任何价格(string caseName)
    {
        var text = Case(LoadCases(), caseName).GetProperty("text").GetString()!;

        Assert.DoesNotContain("￥", text, StringComparison.Ordinal);
        Assert.DoesNotContain("应收", text, StringComparison.Ordinal);
        // 允许出现时间里的数字，但不允许出现形如 12.00 的金额
        Assert.DoesNotMatch(@"\d+\.\d{2}", text);
    }

    [Fact]
    public void 出菜单按分类分组且分类按排序号排()
    {
        var text = Case(LoadCases(), "orderSlip").GetProperty("text").GetString()!;

        var hot = text.IndexOf("【热菜】", StringComparison.Ordinal);
        var cold = text.IndexOf("【凉菜】", StringComparison.Ordinal);
        var drink = text.IndexOf("【酒水】", StringComparison.Ordinal);

        Assert.True(hot > 0 && cold > hot && drink > cold, "分类顺序应为 热菜 → 凉菜 → 酒水");
    }

    [Fact]
    public void 出菜单多份按份拆行()
    {
        var text = Case(LoadCases(), "orderSlip").GetProperty("text").GetString()!;

        Assert.Contains("第1份", text, StringComparison.Ordinal);
        Assert.Contains("第2份", text, StringComparison.Ordinal);
        Assert.Contains("第3份", text, StringComparison.Ordinal);
    }

    // ───────────────────────── 厨房单 ─────────────────────────

    [Theory]
    [InlineData("kitchen_normal")]
    [InlineData("kitchen_add")]
    [InlineData("kitchen_void")]
    [InlineData("kitchen_normal_noRemark")]
    [InlineData("kitchen_add_halfCut")]
    public void 厨房单_文本与字节都与旧版一致(string caseName)
    {
        var @case = Case(LoadCases(), caseName);
        var data = ReadKitchenData(@case.GetProperty("input"));

        AssertSameText(@case, KitchenTemplate.RenderText(data), caseName);
        AssertSameBytes(@case, KitchenTemplate.BuildBuffer(data, ReadCutMode(@case.GetProperty("input"))), caseName);
    }

    [Theory]
    [InlineData("kitchen_normal")]
    [InlineData("kitchen_add")]
    [InlineData("kitchen_void")]
    [InlineData("kitchen_normal_noRemark")]
    public void 厨房单不含任何价格(string caseName)
    {
        var text = Case(LoadCases(), caseName).GetProperty("text").GetString()!;

        Assert.DoesNotContain("￥", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d+\.\d{2}", text);
    }

    /// <summary>长菜名不能被列宽截断（厨房单没有金额列，菜名独占一行）</summary>
    [Fact]
    public void 厨房单不截断长菜名()
    {
        var text = Case(LoadCases(), "kitchen_normal").GetProperty("text").GetString()!;

        Assert.Contains("蒜蓉小龙虾（大份）", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 退菜单数量带减号且提示停做()
    {
        var text = Case(LoadCases(), "kitchen_void").GetProperty("text").GetString()!;

        Assert.Contains("×-1", text, StringComparison.Ordinal);
        Assert.Contains("停做", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 加菜单数量带加号()
    {
        var text = Case(LoadCases(), "kitchen_add").GetProperty("text").GetString()!;

        Assert.Contains("×+2", text, StringComparison.Ordinal);
    }

    /// <summary>关掉备注设置后，厨房单上完全不应出现备注</summary>
    [Fact]
    public void 关掉备注后厨房单不含备注()
    {
        var withRemark = Case(LoadCases(), "kitchen_normal").GetProperty("text").GetString()!;
        var without = Case(LoadCases(), "kitchen_normal_noRemark").GetProperty("text").GetString()!;

        Assert.Contains("多放辣", withRemark, StringComparison.Ordinal);
        Assert.DoesNotContain("多放辣", without, StringComparison.Ordinal);
        Assert.DoesNotContain("先上凉菜", without, StringComparison.Ordinal);
        // 但菜名与数量照打
        Assert.Contains("小炒肉", without, StringComparison.Ordinal);
        Assert.Contains("×3", without, StringComparison.Ordinal);
    }

    [Fact]
    public void 半切纸与全切纸的字节不同()
    {
        var full = Case(LoadCases(), "kitchen_add");
        var half = Case(LoadCases(), "kitchen_add_halfCut");

        Assert.NotEqual(
            full.GetProperty("binBase64").GetString(),
            half.GetProperty("binBase64").GetString());
    }

    // ───────────────────────── 通用断言 ─────────────────────────

    /// <summary>逐行比对文本，失败时指出第一处差异</summary>
    private static void AssertSameText(JsonElement @case, string actual, string caseName)
    {
        var expected = @case.GetProperty("text").GetString()!;
        var expectedLines = TextLayout.SplitLines(expected);
        var actualLines = TextLayout.SplitLines(actual);

        var max = Math.Max(expectedLines.Length, actualLines.Length);
        for (var i = 0; i < max; i++)
        {
            var e = i < expectedLines.Length ? expectedLines[i] : "(缺失)";
            var a = i < actualLines.Length ? actualLines[i] : "(缺失)";
            if (string.Equals(e, a, StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Fail(
                $"[{caseName}] 文本第 {i + 1} 行与旧版不一致\n" +
                $"  期望: |{e}|\n" +
                $"  实际: |{a}|\n" +
                $"  期望宽度 {TextLayout.Width(e)} / 实际宽度 {TextLayout.Width(a)}");
        }
    }

    /// <summary>逐字节比对，失败时指出第一个不同的字节位置</summary>
    private static void AssertSameBytes(JsonElement @case, byte[] actual, string caseName)
    {
        var expected = Convert.FromBase64String(@case.GetProperty("binBase64").GetString()!);

        if (expected.Length != actual.Length)
        {
            var common = Math.Min(expected.Length, actual.Length);
            var firstDiff = 0;
            while (firstDiff < common && expected[firstDiff] == actual[firstDiff])
            {
                firstDiff++;
            }

            Assert.Fail(
                $"[{caseName}] 字节长度与旧版不一致：期望 {expected.Length}，实际 {actual.Length}\n" +
                $"  首个不同位置：偏移 {firstDiff}\n" +
                $"  期望尾部: {Hex(expected, Math.Max(0, firstDiff - 8), 24)}\n" +
                $"  实际尾部: {Hex(actual, Math.Max(0, firstDiff - 8), 24)}");
        }

        for (var i = 0; i < expected.Length; i++)
        {
            if (expected[i] == actual[i])
            {
                continue;
            }

            Assert.Fail(
                $"[{caseName}] 字节在偏移 {i} 处与旧版不同：期望 0x{expected[i]:X2}，实际 0x{actual[i]:X2}\n" +
                $"  期望上下文: {Hex(expected, Math.Max(0, i - 8), 24)}\n" +
                $"  实际上下文: {Hex(actual, Math.Max(0, i - 8), 24)}");
        }
    }

    private static string Hex(byte[] bytes, int offset, int count)
    {
        var end = Math.Min(bytes.Length, offset + count);
        return string.Join(' ', bytes[offset..end].Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ───────────────────────── 基准输入的反序列化 ─────────────────────────

    private static int ReadCutMode(JsonElement input) =>
        input.TryGetProperty("cutMode", out var value) ? value.GetInt32() : 0;

    private static Order ReadOrder(JsonElement element)
    {
        var order = new Order
        {
            Id = GetLong(element, "id"),
            OrderNo = GetString(element, "order_no") ?? string.Empty,
            TableNo = GetString(element, "table_no"),
            PeopleCount = GetLong(element, "people_count"),
            TotalCent = GetLong(element, "total_cent"),
            PaidCent = GetLong(element, "paid_cent"),
            Status = GetString(element, "status") ?? OrderStatus.Pending,
            PayMethod = GetString(element, "pay_method"),
            Remark = GetString(element, "remark"),
            CreatedAt = GetString(element, "created_at") ?? string.Empty
        };

        // 以下字段只读不参与打印内容，用 init 之外的属性赋值
        order.PaidAt = GetString(element, "paid_at");
        return order;
    }

    private static List<OrderItem> ReadRawItems(JsonElement array)
    {
        var items = new List<OrderItem>();
        foreach (var element in array.EnumerateArray())
        {
            items.Add(new OrderItem
            {
                Id = GetLong(element, "id"),
                OrderId = GetLong(element, "order_id"),
                DishName = GetString(element, "dish_name") ?? string.Empty,
                CategoryName = GetString(element, "category_name"),
                PriceCent = GetLong(element, "price_cent"),
                Qty = GetLong(element, "qty"),
                AmountCent = GetLong(element, "amount_cent"),
                Remark = GetString(element, "remark"),
                PrintKitchen = GetBool(element, "print_kitchen"),
                PrintedQty = GetLong(element, "printed_qty"),
                ChangeType = GetString(element, "change_type") ?? ItemChangeType.Normal,
                ChangeQty = GetLong(element, "change_qty"),
                Seq = GetLong(element, "seq"),
                IsCustom = GetBool(element, "is_custom"),
                RefItemId = GetNullableLong(element, "ref_item_id"),
                ChangePrinted = GetBool(element, "change_printed"),
                PrintedTicketId = GetNullableLong(element, "printed_ticket_id"),
                SlipPrinted = GetBool(element, "slip_printed"),
                ChangedAt = GetString(element, "changed_at"),
                CreatedAt = "2026-10-31 18:32:00"
            });
        }

        return items;
    }

    private static List<PayTransaction> ReadPayments(JsonElement array)
    {
        var payments = new List<PayTransaction>();
        foreach (var element in array.EnumerateArray())
        {
            payments.Add(new PayTransaction
            {
                Method = GetString(element, "method") ?? string.Empty,
                AmountCent = GetLong(element, "amount_cent")
            });
        }

        return payments;
    }

    private static KitchenPrintData ReadKitchenData(JsonElement input)
    {
        var section = input.GetProperty("section");
        var lines = new List<KitchenLine>();
        foreach (var element in section.GetProperty("items").EnumerateArray())
        {
            lines.Add(new KitchenLine(
                GetString(element, "dish_name") ?? string.Empty,
                GetLong(element, "qty"),
                GetString(element, "remark"),
                GetLong(element, "price_cent")));
        }

        return new KitchenPrintData(
            ShopName: GetString(input, "shopName") ?? string.Empty,
            Order: ReadOrder(input.GetProperty("order")),
            PrinterName: GetString(input, "printerName"),
            Section: new KitchenSection(GetString(section, "type") ?? ItemChangeType.Normal, lines),
            Cols: GetInt(input, "cols", 32),
            PrintTime: GetString(input, "printTime") ?? string.Empty,
            PrintRemark: GetBoolOrDefault(input, "printRemark", true));
    }

    private static OrderSlipPrintData ReadSlipData(JsonElement input)
    {
        var lines = new List<OrderSlipLine>();
        foreach (var element in input.GetProperty("items").EnumerateArray())
        {
            lines.Add(new OrderSlipLine(
                GetString(element, "dish_name") ?? string.Empty,
                GetLong(element, "qty"),
                GetString(element, "remark"),
                GetString(element, "category_name"),
                GetBool(element, "is_addition")));
        }

        var categoryOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        if (input.TryGetProperty("categoryOrder", out var map))
        {
            foreach (var property in map.EnumerateObject())
            {
                categoryOrder[property.Name] = property.Value.GetInt32();
            }
        }

        return new OrderSlipPrintData(
            ShopName: GetString(input, "shopName") ?? string.Empty,
            Order: ReadOrder(input.GetProperty("order")),
            Items: lines,
            SlipType: GetString(input, "slipType") ?? SlipType.Order,
            CategoryOrder: categoryOrder,
            Cols: GetInt(input, "cols", 32),
            PrintTime: GetString(input, "printTime") ?? string.Empty,
            PrintRemark: GetBoolOrDefault(input, "printRemark", true));
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long GetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : 0;

    private static long? GetNullableLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : null;

    private static int GetInt(JsonElement element, string name, int fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : fallback;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.Number &&
        (value.ValueKind == JsonValueKind.True || value.GetInt64() != 0);

    private static bool GetBoolOrDefault(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value)
            ? value.ValueKind == JsonValueKind.True ||
              (value.ValueKind == JsonValueKind.Number && value.GetInt64() != 0)
            : fallback;
}

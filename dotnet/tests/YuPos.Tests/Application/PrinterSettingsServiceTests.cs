using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印机设置：登记、默认机、分类绑定、测试页。
///
/// <para>
/// <b>为什么"默认机"值得专门测</b>：收银页出票时只认默认机。
/// 默认机错了（或同用途有两台都标着默认），现场表现是"票不知道打哪去了"，
/// 而且没人会想到去查这个。
/// </para>
/// </summary>
public class PrinterSettingsServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public PrinterSettingsServiceTests()
    {
        _db.CreateService();

        // 从"一台都没登记"开始，断言才说得清（TempDatabase 可能预置了厨房机）
        foreach (var printer in _db.Repositories.Printers.All())
        {
            _db.Repositories.Printers.Delete(printer.Id);
        }

        _service = new PrinterSettingsService(_db.Repositories);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly PrinterSettingsService _service;

    // ─────────────────────────── 登记 ───────────────────────────

    [Fact]
    public void 第一台同用途的自动成为默认()
    {
        var first = _service.Add("小票机-A", PrinterUsage.Receipt, 32);
        Assert.True(first.IsDefault);

        // 第二台不自动抢默认
        var second = _service.Add("小票机-B", PrinterUsage.Receipt, 32);
        Assert.False(second.IsDefault);
    }

    [Fact]
    public void 设默认会取消同用途的旧默认但不动另一种用途()
    {
        var receiptA = _service.Add("小票机-A", PrinterUsage.Receipt, 32);
        var receiptB = _service.Add("小票机-B", PrinterUsage.Receipt, 32);
        var kitchen = _service.Add("厨房机", PrinterUsage.Kitchen, 48);

        _service.SetDefault(receiptB.Id);

        Assert.False(_db.Repositories.Printers.GetByKey(receiptA.Id)!.IsDefault);
        Assert.True(_db.Repositories.Printers.GetByKey(receiptB.Id)!.IsDefault);

        // 厨房机的默认不受影响
        Assert.True(_db.Repositories.Printers.GetByKey(kitchen.Id)!.IsDefault);
    }

    /// <summary>同一台 Windows 打印机可以登记两种用途 —— 只有一个出口的小店常这样。</summary>
    [Fact]
    public void 同一台机器可登记两种用途但不能同用途重复()
    {
        _service.Add("HP-1108", PrinterUsage.Receipt, 32);
        _service.Add("HP-1108", PrinterUsage.Kitchen, 48);   // 允许

        var ex = Assert.Throws<DomainValidationException>(() =>
            _service.Add("HP-1108", PrinterUsage.Receipt, 32));

        Assert.Contains("已经登记过", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 打印机名不能为空()
    {
        Assert.Throws<DomainValidationException>(() => _service.Add("  ", PrinterUsage.Receipt, 32));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public void 允许的纸宽是32或48列(int cols)
    {
        var printer = _service.Add($"打印机-{cols}", PrinterUsage.Receipt, cols);
        Assert.Equal(cols, printer.PaperCols);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(58)]
    [InlineData(80)]
    public void 非法纸宽被拒绝(int cols)
    {
        // 直接填"58"是常见误解（那是毫米，不是列数）—— 必须拦住
        Assert.Throws<DomainValidationException>(() =>
            _service.Add($"打印机-{cols}", PrinterUsage.Receipt, cols));
    }

    [Fact]
    public void 用途非法被拒绝()
    {
        Assert.Throws<DomainValidationException>(() => _service.Add("打印机", "unknown", 32));
    }

    [Fact]
    public void 停用默认机会顺手取消默认()
    {
        var printer = _service.Add("小票机", PrinterUsage.Receipt, 32);
        Assert.True(printer.IsDefault);

        _service.SetEnabled(printer.Id, false);

        // "默认机是停用的"这种状态会让人找不到票去哪了，必须清掉
        Assert.False(_db.Repositories.Printers.GetByKey(printer.Id)!.IsDefault);
    }

    [Fact]
    public void 改用途会取消原来的默认()
    {
        var printer = _service.Add("两用机", PrinterUsage.Receipt, 32);
        Assert.True(printer.IsDefault);

        _service.Update(printer.Id, "两用机", PrinterUsage.Kitchen, 48, 0);

        Assert.False(_db.Repositories.Printers.GetByKey(printer.Id)!.IsDefault);
    }

    // ─────────────────────────── 分类绑定 ───────────────────────────

    [Fact]
    public void 分类可以绑多台厨房机也能解绑()
    {
        var kitchenA = _service.Add("厨房机-A", PrinterUsage.Kitchen, 48);
        var kitchenB = _service.Add("厨房机-B", PrinterUsage.Kitchen, 48);
        var category = Category("热菜");

        _service.Bind(category, kitchenA.Id, bound: true);
        _service.Bind(category, kitchenB.Id, bound: true);

        Assert.Equal(2, _service.PrintersOf(category).Count);

        _service.Bind(category, kitchenA.Id, bound: false);

        Assert.Single(_service.PrintersOf(category));
        Assert.Equal(kitchenB.Id, _service.PrintersOf(category)[0].Id);
    }

    [Fact]
    public void 重复绑定不会产生重复记录()
    {
        var kitchen = _service.Add("厨房机", PrinterUsage.Kitchen, 48);
        var category = Category("热菜");

        _service.Bind(category, kitchen.Id, bound: true);
        _service.Bind(category, kitchen.Id, bound: true);

        Assert.Single(_db.Repositories.CategoryPrinters.All());
    }

    /// <summary>小票机不该出现在出品口里 —— 厨房单打到 58mm 上不能用。</summary>
    [Fact]
    public void 小票机不能绑成出品口()
    {
        var receipt = _service.Add("小票机", PrinterUsage.Receipt, 32);
        var category = Category("热菜");

        var ex = Assert.Throws<DomainValidationException>(() =>
            _service.Bind(category, receipt.Id, bound: true));

        Assert.Contains("小票机", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>删打印机要连带清掉绑定，否则分类会指向不存在的机器。</summary>
    [Fact]
    public void 删除打印机会清掉分类绑定()
    {
        var kitchen = _service.Add("厨房机", PrinterUsage.Kitchen, 48);
        var category = Category("热菜");
        _service.Bind(category, kitchen.Id, bound: true);

        _service.Delete(kitchen.Id);

        Assert.Empty(_db.Repositories.CategoryPrinters.All());
        Assert.Empty(_service.All());
    }

    // ─────────────────────────── 测试页 ───────────────────────────

    /// <summary>
    /// 测试页的数字尺必须**正好**等于纸宽 —— 这是它的全部意义。
    /// </summary>
    /// <remarks>
    /// 装机时纸宽填错（58mm 按 80mm 打）会让右边被切掉；
    /// 数字尺正好占满一行，多了少了都一眼看得出来。
    /// </remarks>
    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public void 测试页的数字尺正好等于纸宽(int cols)
    {
        var text = TestPageTemplate.RenderText(
            new TestPageTemplate.TestPageData("测试机", "小票机", cols, "2026-11-01 12:00:00"));

        var ruler = text.Split('\n').First(l => l.StartsWith("0123", StringComparison.Ordinal));

        Assert.Equal(cols, TextLayout.Width(ruler));
        Assert.All(text.Split('\n'), l => Assert.True(TextLayout.Width(l) <= cols, $"超宽行：{l}"));
    }

    [Fact]
    public void 测试页印出打印机名与用途()
    {
        var text = TestPageTemplate.RenderText(
            new TestPageTemplate.TestPageData("HP-1108", "厨房机", 48, "2026-11-01 12:00:00"));

        // 万一选错机器（把厨房单打到小票机），纸上会自己说明
        Assert.Contains("HP-1108", text, StringComparison.Ordinal);
        Assert.Contains("厨房机", text, StringComparison.Ordinal);
        Assert.Contains("80mm", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 测试页超长打印机名会被截断到纸宽内()
    {
        var text = TestPageTemplate.RenderText(
            new TestPageTemplate.TestPageData(
                "一台名字特别特别长的网络打印机型号 XYZ-9999",
                "小票机",
                32,
                "2026-11-01 12:00:00"));

        Assert.All(text.Split('\n'), l => Assert.True(TextLayout.Width(l) <= 32, $"超宽行：{l}"));
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    private long Category(string name)
    {
        var existing = _db.Repositories.Categories.All()
            .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

        return existing?.Id ?? _db.Repositories.Categories.Insert(new Category
        {
            Name = name,
            SortNo = 1,
            IsEnabled = true,
            CreatedAt = "2026-11-01 12:00:00"
        });
    }
}

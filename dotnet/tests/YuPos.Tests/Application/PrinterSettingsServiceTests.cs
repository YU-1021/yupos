using YuPos.Application.Menu;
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

        _menu = _db.CreateMenuService();
        _service = new PrinterSettingsService(_db.Repositories, _menu);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly MenuService _menu;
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

        // 绑定在 menu.json 里（跟着菜单走）
        Assert.Single(_db.Menu.CategoryPrinters);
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

        Assert.Empty(_db.Menu.CategoryPrinters);
        Assert.Empty(_service.All());
    }

    /// <summary>
    /// **打过单的打印机不能删**，只能停用。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是线上报回来的崩溃：删一台打过单的打印机时抛
    /// <c>SQLite Error 19: FOREIGN KEY constraint failed</c>，
    /// 界面上弹出这么一句英文，收银员完全不知道该怎么办
    /// （日志里同一个人连试了三次）。
    /// </para>
    /// <para>
    /// 根因是 <c>print_ticket</c> / <c>print_log</c> 的外键指着它。
    /// 处理方式与"卖过的菜只能停用不能删除"一致：<b>有历史的记录只停用、不抹掉</b>。
    /// </para>
    /// </remarks>
    [Fact]
    public void 打过单的打印机不能删除只能停用()
    {
        var kitchen = _service.Add("厨房机", PrinterUsage.Kitchen, 48);

        // 工单要指向一张真实订单（print_ticket.order_id 是有外键的），
        // 所以先开一张单 —— 顺手也说明"有打印工单"这个前提长什么样
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Repositories.PrintTickets.Insert(new PrintTicket
        {
            OrderId = order.Id,
            TicketNo = "K20261114-0001",
            TicketType = "NORMAL",
            PrinterId = kitchen.Id,
            PrinterName = kitchen.Name,
            PaperCols = 48,
            ItemCount = 1,
            ItemsJson = "[]",
            Status = "SUCCESS",
            CreatedAt = "2026-11-14 19:00:00"
        });

        var ex = Assert.Throws<DomainValidationException>(() => _service.Delete(kitchen.Id));

        // 断言的是**主守卫**的话（带张数），不是兜底 catch 的话：
        // 兜底也能给出"停用"，但主守卫能说清"打过几张单"，排障更有用。
        Assert.Contains("1 张单", ex.Message, StringComparison.Ordinal);
        Assert.Contains("停用", ex.Message, StringComparison.Ordinal);
        Assert.Contains("厨房机", ex.Message, StringComparison.Ordinal);

        // 机器还在（没被删掉一半）
        Assert.Single(_service.All());
    }

    /// <summary>没打过单的打印机可以正常删除 —— 别把"能删"也一起堵死。</summary>
    [Fact]
    public void 没打过单的打印机可以删除()
    {
        var kitchen = _service.Add("临时机", PrinterUsage.Kitchen, 48);

        _service.Delete(kitchen.Id);

        Assert.Empty(_service.All());
    }

    /// <summary>菜品上"指定出品口"指向它时，删除会把该字段置空而不是被外键挡住。</summary>
    /// <remarks>
    /// 指定出品口只是出单路由，没有历史价值；留着反而会让菜品指向不存在的机器。
    /// 菜单在 menu.json，所以这里验的是菜单服务改完文件之后读回来是空的。
    /// </remarks>
    [Fact]
    public void 删除打印机时把菜品上的指定出品口置空()
    {
        var kitchen = _service.Add("厨房机", PrinterUsage.Kitchen, 48);
        var dish = _db.Menu.Dishes.First(d => d.Name == "小炒肉");

        _menu.UpdateDish(dish.Id, dish.Name, 2800, dish.Unit, dish.PrintKitchen, kitchenPrinterId: kitchen.Id);

        _service.Delete(kitchen.Id);

        Assert.Null(_db.Menu.Dishes.First(d => d.Id == dish.Id).KitchenPrinterId);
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

    /// <summary>取某个分类的 id（菜单在 menu.json，所以从菜单服务取，必要时新建）</summary>
    private long Category(string name)
    {
        var existing = _menu.Categories(includeDisabled: true)
            .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

        return existing?.Id ?? _menu.AddCategory(name).Id;
    }
}

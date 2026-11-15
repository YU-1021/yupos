using YuPos.Data.Files;
using YuPos.Domain;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 导出 / 导入：整份换菜单、整份换配置。
/// </summary>
/// <remarks>
/// <para><b>这组用例守的是两条底线</b>：</para>
/// <list type="number">
///   <item><b>导入坏文件不能动现有数据</b> —— 导入是覆盖式，写坏了店主当场就没法开台点菜；</item>
///   <item><b>导入之后历史单据不受影响</b> —— 订单里存的是当时的菜名/价格快照。</item>
/// </list>
/// </remarks>
public class ConfigImportExportTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public ConfigImportExportTests() => _db.CreateService();

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    // ─────────────────────────── 菜单 ───────────────────────────

    [Fact]
    public void 菜单导出再导入能带上改过的价格()
    {
        var menu = _db.CreateMenuService();

        // 先卖一单，留个价格快照
        var dish = menu.AllDishes()[0];
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(dish, qty: 1, categoryName: "热菜");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        var text = menu.ExportText().Replace("\"28.00\"", "\"30.00\"", StringComparison.Ordinal);

        menu.Import(text);

        // 菜单生效
        Assert.Equal(3000, menu.AllDishes().First(d => d.Id == dish.Id).PriceCent);

        // 历史单据还是当时的价
        Assert.Equal(2800, _db.Repositories.OrderItems.ListByOrder(order.Id).Single().PriceCent);
    }

    [Fact]
    public void 导入坏菜单时现有菜单与文件都不动()
    {
        var menu = _db.CreateMenuService();
        var before = File.ReadAllText(menu.FilePath);

        Assert.Throws<DomainValidationException>(() => menu.Import("{ 手滑删了个逗号 "));

        Assert.Equal(before, File.ReadAllText(menu.FilePath));
        Assert.NotEmpty(menu.AllDishes());
    }

    [Fact]
    public void 导入重名菜单会被拦住()
    {
        var menu = _db.CreateMenuService();

        var duplicated = menu.ExportText().Replace("\"米饭\"", "\"小炒肉\"", StringComparison.Ordinal);

        var ex = Assert.Throws<DomainValidationException>(() => menu.Import(duplicated));

        Assert.Contains("重复菜名", ex.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── 配置 ───────────────────────────

    [Fact]
    public void 配置导出再导入能带上改过的桌名()
    {
        _db.Tables.Add("外摆1", "外摆");

        var text = _db.SettingsService.ExportText().Replace("\"外摆1\"", "\"外摆东\"", StringComparison.Ordinal);

        _db.SettingsService.Import(text);

        Assert.Contains(_db.Config.Tables, t => t.Name == "外摆东");
        Assert.DoesNotContain(_db.Config.Tables, t => t.Name == "外摆1");

        // 导入会留一份 .bak（出事了能改回来）
        Assert.NotNull(ConfigFiles.LatestBackup(_db.Config.Path));
    }

    [Fact]
    public void 导入坏配置时现有桌台不动()
    {
        _db.Tables.Add("6", "大厅");
        var before = File.ReadAllText(_db.Config.Path);

        Assert.Throws<DomainValidationException>(() => _db.SettingsService.Import("不是 JSON"));

        Assert.Equal(before, File.ReadAllText(_db.Config.Path));
        Assert.Contains(_db.Config.Tables, t => t.Name == "6");
    }

    [Fact]
    public void 导入的配置缺settings段会被拦住()
    {
        var text = _db.SettingsService.ExportText().Replace("\"settings\":", "\"unknownSection\":", StringComparison.Ordinal);

        var ex = Assert.Throws<DomainValidationException>(() => _db.SettingsService.Import(text));

        Assert.Contains("settings", ex.Message, StringComparison.Ordinal);
    }
}

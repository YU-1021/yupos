using YuPos.Data.Files;
using YuPos.Domain;

namespace YuPos.Tests.Files;

/// <summary>
/// 菜单文件（<c>menu.json</c>）的读写与校验。
///
/// <para>
/// <b>这组用例守的是"店主用记事本改菜单"这条路</b>：改对了要生效，
/// 改错了要能看懂错在哪，改坏了还能回退到上一份可用的备份 ——
/// 而不是开门前卡在一个坏文件上。
/// </para>
/// <para>
/// 每个用例自己一个临时目录：配置目录是<b>按实例</b>传的，
/// 不再有进程级静态覆盖，所以并行跑也互不干扰。
/// </para>
/// </summary>
public class MenuCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-menu-{Guid.NewGuid():N}");

    private static readonly DateTime BaseTime = new(2026, 11, 15, 9, 0, 0);

    /// <summary>每次写盘的时间戳往后走一秒，备份文件名才不会互相覆盖</summary>
    private int _tick;

    public MenuCatalogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    // ─────────────────────────── 解析与校验 ───────────────────────────

    [Fact]
    public void 跨分类同名菜是允许的()
    {
        // 与库里的 ux_dish_name_category 同宽：唯一性只到"同一个分类"
        var document = MenuFile.Parse(Serialize(
            categories: [Category(1, "主食"), Category(2, "酒水")],
            dishes:
            [
                Dish(1, 1, "米饭", "3.00"),
                Dish(2, 2, "米饭", "5.00")
            ]));

        Assert.Equal(2, document.Dishes.Count);
    }

    [Fact]
    public void 同一分类里重名要拦住()
    {
        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse(Serialize(
            categories: [Category(1, "热菜")],
            dishes:
            [
                Dish(1, 1, "小炒肉", "28.00"),
                Dish(2, 1, "小炒肉", "38.00")
            ])));

        Assert.Contains("重复菜名", ex.Message, StringComparison.Ordinal);
        Assert.Contains("小炒肉", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-1.00")]
    [InlineData("二十八")]
    [InlineData("28.567")]
    [InlineData("")]
    public void 价格看不懂要拦住(string price)
    {
        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse(Serialize(
            categories: [Category(1, "热菜")],
            dishes: [Dish(1, 1, "小炒肉", price)])));

        Assert.Contains("价格", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 菜品指向不存在的分类要拦住()
    {
        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse(Serialize(
            categories: [Category(1, "热菜")],
            dishes: [Dish(1, 99, "小炒肉", "28.00")])));

        Assert.Contains("不存在的分类", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 菜品id撞号要拦住()
    {
        // 撞号会让订单挂到错的菜上，比"必须手改"严重得多
        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse(Serialize(
            categories: [Category(1, "热菜")],
            dishes:
            [
                Dish(7, 1, "小炒肉", "28.00"),
                Dish(7, 1, "拍黄瓜", "12.00")
            ])));

        Assert.Contains("id 重复", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 格式版本高于程序要拦住并提示升级()
    {
        var document = Serialize(categories: [], dishes: []).Replace(
            "\"format\": 1",
            "\"format\": 99",
            StringComparison.Ordinal);

        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse(document));

        Assert.Contains("请升级程序", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 坏JSON的报错要带上文件路径()
    {
        var path = MenuFile.PathIn(_dir);

        var ex = Assert.Throws<DomainValidationException>(() => MenuFile.Parse("{ 这不是 JSON", path));

        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── 载入与落盘 ───────────────────────────

    [Fact]
    public void 第一次载入会从数据库导出并落盘()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));

        Assert.True(File.Exists(catalog.Path));
        Assert.Equal(2800, Cents(catalog.Dishes[0].PriceYuan));
    }

    [Fact]
    public void 文件存在时以文件为准不再问数据库()
    {
        Load(exporter: () => Document(priceYuan: "28.00"));

        var exporterCalled = false;
        var reloaded = Load(exporter: () =>
        {
            exporterCalled = true;
            return Document(priceYuan: "99.00");
        });

        Assert.False(exporterCalled);
        Assert.Equal(2800, Cents(reloaded.Dishes[0].PriceYuan));
    }

    [Fact]
    public void 手改文件后重新载入就生效()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));

        // 模拟记事本改价：直接改文件文本
        var text = File.ReadAllText(catalog.Path).Replace("\"28.00\"", "\"30.00\"", StringComparison.Ordinal);
        File.WriteAllText(catalog.Path, text);

        catalog.ReloadFromDisk();

        Assert.Equal(3000, Cents(catalog.Dishes[0].PriceYuan));
    }

    [Fact]
    public void 改菜单会立刻写进文件并留下一份备份()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));

        ChangePrice(catalog, "30.00");

        Assert.Equal(3000, Cents(ReadFromDisk(catalog).Dishes[0].PriceYuan));
        Assert.NotNull(ConfigFiles.LatestBackup(catalog.Path));
    }

    /// <summary>
    /// **坏文件不会被复制成"最新备份"。**
    /// </summary>
    /// <remarks>
    /// 备份的意义是"能用的上一版"，不是"上次的字节"。
    /// 把一份解析不动的 menu.json 复制成 `.bak`，等于让
    /// "主文件坏了就回退最近备份"这条路也一起坏掉 —— 两道保险同时失效。
    /// 反向验证点：去掉 <c>MenuFile.Save</c> 的健康检查，本用例必红。
    /// </remarks>
    [Fact]
    public void 坏文件不会被复制成备份()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));

        // 手滑改坏主文件（解析不动）
        File.WriteAllText(catalog.Path, "{ 手滑删了个逗号 ");

        // 再触发一次保存：坏文件不该被留成 .bak
        ChangePrice(catalog, "30.00");

        Assert.Null(ConfigFiles.LatestBackup(catalog.Path));

        // 主文件已经是好的新内容
        Assert.Equal(3000, Cents(ReadFromDisk(catalog).Dishes[0].PriceYuan));
    }

    // ─────────────────────────── 坏文件回退 ───────────────────────────

    [Fact]
    public void 文件改坏时回退到上一份备份并给出告警()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));

        // 一次改价 → 备份里就是"改价前"的 28.00
        ChangePrice(catalog, "30.00");

        File.WriteAllText(catalog.Path, "{ 手滑删了个逗号 ");

        var warnings = new List<string>();
        var recovered = Load(warn: warnings.Add);

        Assert.Equal(2800, Cents(recovered.Dishes[0].PriceYuan));
        Assert.Single(warnings);
        Assert.Contains("回退", warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void 没有备份又改坏了就直接报错而不是悄悄用空菜单()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));
        File.WriteAllText(catalog.Path, "不是 JSON");

        var ex = Assert.Throws<DomainValidationException>(() => Load());

        Assert.Contains(catalog.Path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 写盘失败时内存与磁盘都保持原样()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));
        var before = File.ReadAllText(catalog.Path);

        // 价格填成看不懂的内容 → 校验在写盘之前就拦下来
        Assert.Throws<DomainValidationException>(() =>
            catalog.Mutate(document => document with
            {
                Dishes = [document.Dishes[0] with { PriceYuan = "二十八块" }]
            }));

        Assert.Equal(2800, Cents(catalog.Dishes[0].PriceYuan));
        Assert.Equal(before, File.ReadAllText(catalog.Path));
    }

    [Fact]
    public void 内容没变化就不写盘也不堆备份()
    {
        var catalog = Load(exporter: () => Document(priceYuan: "28.00"));
        var before = File.ReadAllText(catalog.Path);

        catalog.Mutate(document => document);

        Assert.Null(ConfigFiles.LatestBackup(catalog.Path));
        Assert.Equal(before, File.ReadAllText(catalog.Path));
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    private MenuCatalog Load(Func<MenuDocument>? exporter = null, Action<string>? warn = null) =>
        MenuCatalog.Load(_dir, exporter, () => BaseTime.AddSeconds(_tick++), warn);

    private static MenuDocument ReadFromDisk(MenuCatalog catalog) =>
        MenuFile.Parse(File.ReadAllText(catalog.Path), catalog.Path);

    private static void ChangePrice(MenuCatalog catalog, string priceYuan) =>
        catalog.Mutate(document => document with
        {
            Dishes = [document.Dishes[0] with { PriceYuan = priceYuan }]
        });

    private static long Cents(string priceYuan) =>
        Money.TryParseYuan(priceYuan, out var cents)
            ? cents
            : throw new InvalidOperationException($"价格「{priceYuan}」读不出来");

    private static CategoryRow Category(long id, string name) => new(id, name, id, true);

    private static DishRow Dish(long id, long categoryId, string name, string priceYuan) =>
        new(id, categoryId, name, priceYuan, "份", Code: null, PrintKitchen: true,
            KitchenPrinterId: null, IsEnabled: true, SortNo: id);

    private static MenuDocument Document(string priceYuan) => new(
        MenuDocument.CurrentFormat,
        [Category(1, "热菜")],
        [Dish(1, 1, "小炒肉", priceYuan)]);

    private static string Serialize(
        IReadOnlyList<CategoryRow> categories,
        IReadOnlyList<DishRow> dishes) =>
        MenuFile.Serialize(new MenuDocument(MenuDocument.CurrentFormat, categories, dishes));
}

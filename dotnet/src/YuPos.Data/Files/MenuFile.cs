using Microsoft.Data.Sqlite;
using System.Text.Json;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Data.Files;

/// <summary>文件里的分类（Id 是稳定标识，订单与出品口绑定靠它）</summary>

public sealed record CategoryRow(long Id, string Name, long SortNo, bool IsEnabled);

/// <summary>文件里的菜品（PriceYuan 是**元**，形如 "28.00" —— 文件是给人改的，所以不写分）</summary>

public sealed record DishRow(
    long Id,
    long CategoryId,
    string Name,
    string PriceYuan,
    string Unit,
    string? Code,
    bool PrintKitchen,
    long? KitchenPrinterId,
    bool IsEnabled,
    long SortNo);

/// <summary>分类 → 出品口 的兜底绑定（一个分类可绑多台，实现一菜多打）</summary>

public sealed record CategoryPrinterRow(long CategoryId, long PrinterId);

/// <summary><c>menu.json</c> 的结构</summary>
/// <param name="Format">格式版本</param>
/// <param name="Categories">分类</param>
/// <param name="Dishes">菜品</param>
/// <param name="CategoryPrinters">
/// 分类 → 出品口绑定。跟着菜单走而不是跟着打印机走：它是"哪类菜从哪个口出"的
/// 出单路由规则（烧烤走烧烤档），本来就属于菜单；<b>可以为 null</b>（老文件没有这一段）
/// </param>
public sealed record MenuDocument(
    int Format,
    IReadOnlyList<CategoryRow> Categories,
    IReadOnlyList<DishRow> Dishes,
    IReadOnlyList<CategoryPrinterRow>? CategoryPrinters = null)
{
    /// <summary>当前格式版本</summary>
    public const int CurrentFormat = 1;

    /// <summary>空菜单</summary>
    public static MenuDocument Empty => new(CurrentFormat, [], []);

    /// <summary>分类→出品口绑定（null 当空处理，省得每个调用点判空）</summary>
    public IReadOnlyList<CategoryPrinterRow> Bindings => CategoryPrinters ?? [];
}

/// <summary>菜单文件读写（<c>menu.json</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么菜单单独一个文件</b>（用户 2026-11-15 定稿）：菜品价格是店里天天要动的东西，
/// 用记事本改完保存最省事；塞进数据库反而要开工具、写 SQL。
/// 数据库从此只放订单。
/// </para>
/// <para>
/// <b>价格写成"元"而不是"分"</b>：文件是给人看的。<c>"28.00"</c> 比 <c>2800</c> 直观，
/// 改错的风险也小；读入时统一走 <see cref="Money.TryParseYuan"/> 转回分。
/// </para>
/// <para>
/// <b>校验的宽度与程序里一致</b>：菜名在<b>同一个分类内</b>唯一（对齐库里的唯一索引，
/// 也允许"主食"和"酒水"里各有一份米饭）；分类名全局唯一（分类是页签，重名分不清）。
/// 比这更严会把店主合法的菜单挡在门外，更松则会在点菜时出歧义。
/// </para>
/// </remarks>
public static class MenuFile
{
    public const string FileName = "menu.json";

    /// <summary>菜名长度上限（与界面新增菜品时的校验一致）</summary>
    public const int MaxDishNameLength = 20;

    /// <summary>单位长度上限（份 / 斤 / 瓶 / 例）</summary>
    public const int MaxUnitLength = 4;

    /// <summary>助记码长度上限</summary>
    public const int MaxCodeLength = 16;

    /// <summary>分类条数上限（防"导入一个几万条的假文件把界面卡死"）</summary>
    public const int MaxCategories = 100;

    /// <summary>菜品条数上限</summary>
    public const int MaxDishes = 2000;

    /// <summary>报错时截断超长名称，避免错误弹窗本身被撑爆</summary>
    private static string Cut(string text) =>
        text.Length <= 12 ? text : text[..12] + "…";

    /// <summary>菜单文件路径（走默认目录解析；生产装配请用 <see cref="PathIn"/> 传目录）</summary>
    public static string Path => ConfigFiles.PathOf(FileName);

    /// <summary>指定目录下的菜单文件路径</summary>
    public static string PathIn(string directory) => ConfigFiles.Combine(directory, FileName);

    /// <summary>
    /// 从数据库导出（搬存量用）。
    /// </summary>
    /// <remarks>
    /// <b>表已经不存在时返回空菜单 / 示例菜单</b>：v3 迁移把 <c>category</c> / <c>dish</c> /
    /// <c>category_printer</c> 删掉之后，"全新安装"的库里根本没有这三张表。
    /// 先查 <c>sqlite_master</c> 而不是 try/catch，是为了让"表没了"与"查询出错"不混为一谈。
    /// </remarks>
    public static MenuDocument FromDatabase(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var hasCategories = TableExists(connection, "category");
        var hasDishes = TableExists(connection, "dish");

        if (!hasCategories && !hasDishes)
        {
            // 全新安装（v3 之后）：给一份示例菜单，店主改文件即可
            return DefaultDocument();
        }

        // 这几张表在 v3 已经删了，所以它们**不进** Repositories（那里只留现有的 7 张）。
        // 这里按需临时建仓储，只为了把旧库里的数据读出来 —— 读不到就说明没表。
        var categories = new SqliteRepository<Category>(connection, "category", "id").All()
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)
            .Select(c => new CategoryRow(c.Id, c.Name, c.SortNo, c.IsEnabled))
            .ToList();

        var dishes = new SqliteRepository<Dish>(connection, "dish", "id").All()
            .OrderBy(d => d.SortNo)
            .ThenBy(d => d.Id)
            .Select(d => new DishRow(
                d.Id,
                d.CategoryId,
                d.Name,
                Money.ToYuanText(d.PriceCent),
                d.Unit,
                d.Code,
                d.PrintKitchen,
                d.KitchenPrinterId,
                d.IsEnabled,
                d.SortNo))
            .ToList();

        IReadOnlyList<CategoryPrinterRow> bindings = [];

        if (TableExists(connection, "category_printer"))
        {
            bindings = [.. new CategoryPrinterRepository(connection).All()
                .OrderBy(link => link.CategoryId)
                .ThenBy(link => link.PrinterId)
                .Select(link => new CategoryPrinterRow(link.CategoryId, link.PrinterId))];
        }

        return new MenuDocument(MenuDocument.CurrentFormat, categories, dishes, bindings);
    }

    /// <summary>
    /// 全新安装的示例菜单：四个分类 + 每类几道菜。
    /// </summary>
    /// <remarks>
    /// 只是为了让程序一开始就能跑通；正式使用前在菜单管理里改成自家菜单
    /// （或者直接用记事本改 <c>menu.json</c>）。
    /// </remarks>
    public static MenuDocument DefaultDocument()
    {
        var categories = new List<CategoryRow>
        {
            new(1, "热菜", 1, true),
            new(2, "凉菜", 2, true),
            new(3, "主食", 3, true),
            new(4, "酒水饮料", 4, true)
        };

        (long Category, string Name, string Price, string Unit, bool Kitchen)[] rows =
        [
            (1, "小炒肉", "28.00", "份", true),
            (1, "蒜蓉小龙虾（大份）", "128.00", "份", true),
            (1, "拍黄瓜", "12.00", "份", true),
            (2, "凉拌木耳", "16.00", "份", true),
            (2, "花生毛豆", "10.00", "份", true),
            (3, "米饭", "3.00", "份", true),
            (3, "炒河粉", "15.00", "份", true),
            (4, "冰镇啤酒", "8.00", "瓶", false),
            (4, "可乐", "5.00", "罐", false),
            (4, "矿泉水", "3.00", "瓶", false)
        ];

        var dishes = rows
            .Select((row, index) => new DishRow(
                index + 1,
                row.Category,
                row.Name,
                row.Price,
                row.Unit,
                Code: null,
                row.Kitchen,
                KitchenPrinterId: null,
                IsEnabled: true,
                SortNo: index + 1))
            .ToList();

        return new MenuDocument(MenuDocument.CurrentFormat, categories, dishes);
    }

    /// <summary>某张表在不在（迁移删表之后要靠它决定"导出存量"还是"给默认值"）</summary>
    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        command.Parameters.AddWithValue("$name", table);

        return command.ExecuteScalar() is not null;
    }

    /// <summary>序列化成文件内容</summary>
    public static string Serialize(MenuDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return JsonSerializer.Serialize(document, ConfigFiles.Json);
    }

    /// <summary>
    /// 解析文件内容并校验。
    /// </summary>
    /// <param name="json">文件内容</param>
    /// <param name="path">文件路径，只用于把报错指到具体文件上（可空）</param>
    /// <exception cref="DomainValidationException">
    /// 格式版本不认识、重名、重号、价格非法、分类不存在 —— 一律拒绝，让现有数据不动。
    /// </exception>
    public static MenuDocument Parse(string json, string? path = null)
    {
        var where = string.IsNullOrWhiteSpace(path) ? string.Empty : $"（文件：{path}）";

        MenuDocument? document;

        try
        {
            document = JsonSerializer.Deserialize<MenuDocument>(json, ConfigFiles.Json);
        }
        catch (JsonException ex)
        {
            throw new DomainValidationException($"菜单文件不是合法的 JSON{where}：{ex.Message}");
        }

        if (document is null)
        {
            throw new DomainValidationException($"菜单文件是空的{where}");
        }

        if (document.Format > MenuDocument.CurrentFormat)
        {
            throw new DomainValidationException(
                $"菜单文件格式版本 {document.Format} 高于本程序支持的 {MenuDocument.CurrentFormat}，请升级程序{where}");
        }

        if (document.Format <= 0)
        {
            throw new DomainValidationException($"菜单文件格式版本 {document.Format} 不合法（应 ≥ 1）{where}");
        }

        if (document.Categories is null || document.Dishes is null)
        {
            throw new DomainValidationException($"菜单文件缺少 categories 或 dishes{where}");
        }

        // 条数上限：一个几万条的导入文件会让界面在 UI 线程上长时间卡死
        if (document.Categories.Count > MaxCategories || document.Dishes.Count > MaxDishes)
        {
            throw new DomainValidationException(
                $"菜单条目过多（分类 {document.Categories.Count}/{MaxCategories}、"
                + $"菜品 {document.Dishes.Count}/{MaxDishes}）{where}");
        }

        RequireUniqueIds(document.Categories.Select(c => c.Id), "分类", where);
        RequireUniqueIds(document.Dishes.Select(d => d.Id), "菜品", where);

        var duplicateCategoryNames = document.Categories
            .GroupBy(c => c.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicateCategoryNames.Count > 0)
        {
            throw new DomainValidationException(
                $"菜单里有重复的分类名：{string.Join("、", duplicateCategoryNames)}{where}");
        }

        var categoryIds = document.Categories.Select(c => c.Id).ToHashSet();

        // 菜名唯一性的范围是"同一个分类"，与库里的 ux_dish_name_category 一致
        var duplicateDishes = document.Dishes
            .GroupBy(d => (d.CategoryId, d.Name), TupleComparer.Instance)
            .Where(g => g.Count() > 1)
            .Select(g => g.First().Name)
            .ToList();

        if (duplicateDishes.Count > 0)
        {
            // 重名会导致"点的是哪道菜"分不清，直接拒绝比猜好
            throw new DomainValidationException(
                $"同一个分类里有重复菜名：{string.Join("、", duplicateDishes)}{where}");
        }

        foreach (var dish in document.Dishes)
        {
            if (string.IsNullOrWhiteSpace(dish.Name))
            {
                throw new DomainValidationException($"菜品 id {dish.Id} 没有菜名{where}");
            }

            if (string.IsNullOrWhiteSpace(dish.Unit))
            {
                throw new DomainValidationException($"菜品「{dish.Name}」没有单位（份 / 斤 / 瓶）{where}");
            }

            if (!categoryIds.Contains(dish.CategoryId))
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」指向不存在的分类 {dish.CategoryId}{where}");
            }

            if (!Money.TryParseYuan(dish.PriceYuan, out var cents))
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」的价格「{dish.PriceYuan}」看不懂（应形如 28.00）{where}");
            }

            if (cents < 0)
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」的价格是负数（{dish.PriceYuan}）{where}");
            }

            // **长度与条数上限**：界面新增菜品时是拦着的（菜名 ≤20、单位 ≤4），
            // 导入这条路原来不做，于是一条一万字的菜名能进菜单并被打上小票/厨房单 ——
            // 排版崩、纸刷屏，而且下一次任何写操作都会把它写回文件。
            if (dish.Name.Trim().Length > MaxDishNameLength)
            {
                throw new DomainValidationException(
                    $"菜品「{Cut(dish.Name)}」的名字太长（最多 {MaxDishNameLength} 个字）{where}");
            }

            if (dish.Unit.Trim().Length > MaxUnitLength)
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」的单位太长（最多 {MaxUnitLength} 个字）{where}");
            }

            if (!string.IsNullOrWhiteSpace(dish.Code) && dish.Code.Trim().Length > MaxCodeLength)
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」的助记码太长（最多 {MaxCodeLength} 个字符）{where}");
            }
        }

        // 出品口绑定：老文件没有这一段（null），统一归一成空列表，下游不用判空
        foreach (var link in document.Bindings)
        {
            if (!categoryIds.Contains(link.CategoryId))
            {
                throw new DomainValidationException(
                    $"出品口绑定指向不存在的分类 {link.CategoryId}{where}");
            }

            if (link.PrinterId <= 0)
            {
                throw new DomainValidationException(
                    $"分类 {link.CategoryId} 绑定了无效的打印机 id {link.PrinterId}{where}");
            }
        }

        // 归一：老文件没有这一段（null）也统一成空列表，下游不用判空
        return document with { CategoryPrinters = document.Bindings };
    }

    /// <summary>写入菜单文件（原子写 + 留备份）</summary>
    /// <remarks>
    /// 备份前先确认旧文件**解析得动**：把一份坏文件复制成 <c>.bak</c>，
    /// 等于让"主文件坏了就回退最近备份"这条路也一起坏掉。
    /// </remarks>
    public static void Save(string directory, MenuDocument document, string stamp) =>
        ConfigFiles.Write(
            PathIn(directory),
            Serialize(document),
            stamp,
            isHealthy: raw =>
            {
                try
                {
                    Parse(raw);
                    return true;
                }
                catch (DomainValidationException)
                {
                    return false;
                }
            });

    /// <summary>
    /// 读取菜单文件；文件不存在时**从数据库导出一次**并落盘。
    /// </summary>
    /// <remarks>
    /// 首次升级上来时库里还有菜单，文件还没有 —— 这一步把存量接过去，
    /// 之后文件就是权威源。
    /// </remarks>
    public static MenuDocument LoadOrCreateFromDatabase(SqliteConnection connection, string directory, string stamp)
    {
        var path = PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var exported = FromDatabase(connection);

            Save(directory, exported, stamp);

            return exported;
        }

        return Parse(raw, path);
    }

    private static void RequireUniqueIds(IEnumerable<long> ids, string what, string where)
    {
        var duplicates = ids
            .GroupBy(id => id)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Count > 0)
        {
            // 撞号会让订单挂到错的菜上，比"必须手改"严重得多
            throw new DomainValidationException(
                $"菜单里{what} id 重复：{string.Join("、", duplicates)}{where}");
        }
    }

    /// <summary>按 (分类, 菜名) 分组用的比较器</summary>
    private sealed class TupleComparer : IEqualityComparer<(long CategoryId, string Name)>
    {
        public static readonly TupleComparer Instance = new();

        public bool Equals((long CategoryId, string Name) x, (long CategoryId, string Name) y) =>
            x.CategoryId == y.CategoryId && string.Equals(x.Name, y.Name, StringComparison.Ordinal);

        public int GetHashCode((long CategoryId, string Name) obj) =>
            HashCode.Combine(obj.CategoryId, StringComparer.Ordinal.GetHashCode(obj.Name));
    }
}

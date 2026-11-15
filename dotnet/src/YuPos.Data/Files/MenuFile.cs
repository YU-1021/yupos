using System.Text.Json;
using Repos = YuPos.Data.Repositories.Repositories;
using YuPos.Domain;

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

/// <summary><c>menu.json</c> 的结构</summary>
public sealed record MenuDocument(
    int Format,
    IReadOnlyList<CategoryRow> Categories,
    IReadOnlyList<DishRow> Dishes)
{
    /// <summary>当前格式版本</summary>
    public const int CurrentFormat = 1;

    /// <summary>空菜单</summary>
    public static MenuDocument Empty => new(CurrentFormat, [], []);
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

    /// <summary>菜单文件路径（走默认目录解析；生产装配请用 <see cref="PathIn"/> 传目录）</summary>
    public static string Path => ConfigFiles.PathOf(FileName);

    /// <summary>指定目录下的菜单文件路径</summary>
    public static string PathIn(string directory) => ConfigFiles.Combine(directory, FileName);

    /// <summary>从数据库导出（库里那份现在是权威源，本次只做导出）</summary>
    public static MenuDocument FromDatabase(Repos repositories)
    {
        ArgumentNullException.ThrowIfNull(repositories);

        var categories = repositories.Categories.All()
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)
            .Select(c => new CategoryRow(c.Id, c.Name, c.SortNo, c.IsEnabled))
            .ToList();

        var dishes = repositories.Dishes.All()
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

        return new MenuDocument(MenuDocument.CurrentFormat, categories, dishes);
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

        if (document.Categories is null || document.Dishes is null)
        {
            throw new DomainValidationException($"菜单文件缺少 categories 或 dishes{where}");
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
        }

        return document;
    }

    /// <summary>写入菜单文件（原子写 + 留备份）</summary>
    public static void Save(string directory, MenuDocument document, string stamp) =>
        ConfigFiles.Write(PathIn(directory), Serialize(document), stamp);

    /// <summary>
    /// 读取菜单文件；文件不存在时**从数据库导出一次**并落盘。
    /// </summary>
    /// <remarks>
    /// 首次升级上来时库里还有菜单，文件还没有 —— 这一步把存量接过去，
    /// 之后文件就是权威源。
    /// </remarks>
    public static MenuDocument LoadOrCreateFromDatabase(Repos repositories, string directory, string stamp)
    {
        var path = PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var exported = FromDatabase(repositories);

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

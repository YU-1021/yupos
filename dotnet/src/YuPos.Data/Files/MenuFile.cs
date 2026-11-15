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
/// </remarks>
public static class MenuFile
{
    public const string FileName = "menu.json";

    /// <summary>菜单文件路径</summary>
    public static string Path => ConfigFiles.PathOf(FileName);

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
                d.PrintKitchen,
                d.KitchenPrinterId,
                d.IsEnabled,
                d.SortNo))
            .ToList();

        return new MenuDocument(MenuDocument.CurrentFormat, categories, dishes);
    }

    /// <summary>序列化成文件内容</summary>
    public static string Serialize(MenuDocument document) =>
        JsonSerializer.Serialize(document, ConfigFiles.Json);

    /// <summary>
    /// 解析文件内容并校验。
    /// </summary>
    /// <exception cref="DomainValidationException">
    /// 格式版本不认识、菜品名重复、价格非法、分类不存在 —— 一律拒绝，让现有数据不动。
    /// </exception>
    public static MenuDocument Parse(string json)
    {
        MenuDocument? document;

        try
        {
            document = JsonSerializer.Deserialize<MenuDocument>(json, ConfigFiles.Json);
        }
        catch (JsonException ex)
        {
            throw new DomainValidationException($"菜单文件不是合法的 JSON：{ex.Message}");
        }

        if (document is null)
        {
            throw new DomainValidationException("菜单文件是空的");
        }

        if (document.Format > MenuDocument.CurrentFormat)
        {
            throw new DomainValidationException(
                $"菜单文件格式版本 {document.Format} 高于本程序支持的 {MenuDocument.CurrentFormat}，请升级程序");
        }

        var categoryIds = document.Categories.Select(c => c.Id).ToHashSet();

        var duplicateNames = document.Dishes
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicateNames.Count > 0)
        {
            // 重名会导致"导入后哪道菜是哪个"分不清，直接拒绝比猜好
            throw new DomainValidationException(
                $"菜单里有重复菜名：{string.Join("、", duplicateNames)}");
        }

        foreach (var dish in document.Dishes)
        {
            if (!categoryIds.Contains(dish.CategoryId))
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」指向不存在的分类 {dish.CategoryId}");
            }

            if (!Money.TryParseYuan(dish.PriceYuan, out _))
            {
                throw new DomainValidationException(
                    $"菜品「{dish.Name}」的价格「{dish.PriceYuan}」看不懂（应形如 28.00）");
            }
        }

        return document;
    }

    /// <summary>写入菜单文件（原子写 + 留备份）</summary>
    public static void Save(MenuDocument document, string stamp) =>
        ConfigFiles.Write(Path, Serialize(document), stamp);

    /// <summary>
    /// 读取菜单文件；文件不存在时**从数据库导出一次**并落盘。
    /// </summary>
    /// <remarks>
    /// 首次升级上来时库里还有菜单，文件还没有 —— 这一步把存量接过去，
    /// 之后文件就是权威源。
    /// </remarks>
    public static MenuDocument LoadOrCreateFromDatabase(Repos repositories, string stamp)
    {
        var raw = ConfigFiles.Read(Path);

        if (raw is null)
        {
            var exported = FromDatabase(repositories);

            Save(exported, stamp);

            return exported;
        }

        return Parse(raw);
    }
}

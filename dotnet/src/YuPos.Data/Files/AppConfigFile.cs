using System.Text.Json;
using YuPos.Domain;
using YuPos.Domain.Runtime;
using Repos = YuPos.Data.Repositories.Repositories;

namespace YuPos.Data.Files;

/// <summary>文件里的桌台（Name 是唯一标识，订单里的 table_no 存的就是它）</summary>
public sealed record TableRow(long Id, string Name, string Area, long SortNo, bool IsEnabled);

/// <summary>文件里的操作员（PwdHash 是 scrypt 哈希，为空表示该账号免密）</summary>
public sealed record OperatorRow(long Id, string Name, string? PwdHash, string Role, bool IsEnabled);

/// <summary>文件里的打印机（Usage 是 KITCHEN / RECEIPT 等）</summary>
public sealed record PrinterRow(
    long Id,
    string Name,
    string Usage,
    long PaperCols,
    long CutMode,
    bool IsDefault,
    bool IsEnabled);

/// <summary><c>app-config.json</c> 的结构：除菜单以外的一切配置</summary>
public sealed record AppConfigDocument(
    int Format,
    AppSettings Settings,
    IReadOnlyList<TableRow> Tables,
    IReadOnlyList<OperatorRow> Operators,
    IReadOnlyList<PrinterRow> Printers)
{
    /// <summary>当前格式版本</summary>
    public const int CurrentFormat = 1;
}

/// <summary>
/// 其余配置的读写（<c>app-config.json</c>）：店内设置 + 桌台 + 操作员 + 打印机。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="MenuFile"/> 配套：菜单一个文件（天天要改价），其余一个文件（开业配好很少动）。
/// 数据库只留订单。
/// </para>
/// <para>
/// <b>为什么密码哈希也进文件</b>：不带的话，导入一次配置就把登录密码弄丢了。
/// 代价是这个文件不能再随便传出去 —— 界面上会提示，文档里也写明。
/// </para>
/// </remarks>
public static class AppConfigFile
{
    public const string FileName = "app-config.json";

    /// <summary>配置文件路径（走默认目录解析；生产装配请用 <see cref="PathIn"/> 传目录）</summary>
    public static string Path => ConfigFiles.PathOf(FileName);

    /// <summary>指定目录下的配置文件路径</summary>
    public static string PathIn(string directory) => ConfigFiles.Combine(directory, FileName);

    /// <summary>从数据库导出（库里那份现在是权威源）</summary>
    public static AppConfigDocument FromDatabase(Repos repositories, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        ArgumentNullException.ThrowIfNull(settings);

        var tables = repositories.DiningTables.All()
            .OrderBy(t => t.SortNo)
            .ThenBy(t => t.Id)
            .Select(t => new TableRow(t.Id, t.Name, t.Area, t.SortNo, t.IsEnabled))
            .ToList();

        var operators = repositories.Operators.All()
            .OrderBy(o => o.Id)
            .Select(o => new OperatorRow(o.Id, o.Name, o.PwdHash, o.Role, o.IsEnabled))
            .ToList();

        var printers = repositories.Printers.All()
            .OrderBy(p => p.Id)
            .Select(p => new PrinterRow(
                p.Id, p.Name, p.Usage, p.PaperCols, p.CutMode, p.IsDefault, p.IsEnabled))
            .ToList();

        return new AppConfigDocument(AppConfigDocument.CurrentFormat, settings, tables, operators, printers);
    }

    /// <summary>序列化成文件内容</summary>
    public static string Serialize(AppConfigDocument document) =>
        JsonSerializer.Serialize(document, ConfigFiles.Json);

    /// <summary>
    /// 解析并校验。
    /// </summary>
    /// <exception cref="DomainValidationException">
    /// 格式版本不认识、桌台/操作员/打印机重名、缺名称 —— 一律拒绝，现有配置不动。
    /// </exception>
    public static AppConfigDocument Parse(string json)
    {
        AppConfigDocument? document;

        try
        {
            document = JsonSerializer.Deserialize<AppConfigDocument>(json, ConfigFiles.Json);
        }
        catch (JsonException ex)
        {
            throw new DomainValidationException($"配置文件不是合法的 JSON：{ex.Message}");
        }

        if (document is null)
        {
            throw new DomainValidationException("配置文件是空的");
        }

        if (document.Format > AppConfigDocument.CurrentFormat)
        {
            throw new DomainValidationException(
                $"配置文件格式版本 {document.Format} 高于本程序支持的 {AppConfigDocument.CurrentFormat}，请升级程序");
        }

        if (document.Settings is null)
        {
            throw new DomainValidationException("配置文件缺少 settings（店内设置）");
        }

        RequireUnique(document.Tables.Select(t => t.Name), "桌台");
        RequireUnique(document.Operators.Select(o => o.Name), "操作员");
        RequireUnique(document.Printers.Select(p => p.Name), "打印机");

        return document;
    }

    /// <summary>写入配置文件（原子写 + 留备份）</summary>
    public static void Save(string directory, AppConfigDocument document, string stamp) =>
        ConfigFiles.Write(PathIn(directory), Serialize(document), stamp);

    /// <summary>
    /// 读取配置文件；不存在时**从数据库导出一次**并落盘。
    /// </summary>
    public static AppConfigDocument LoadOrCreateFromDatabase(
        Repos repositories,
        AppSettings settings,
        string directory,
        string stamp)
    {
        var path = PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var exported = FromDatabase(repositories, settings);

            Save(directory, exported, stamp);

            return exported;
        }

        return Parse(raw);
    }

    private static void RequireUnique(IEnumerable<string> names, string what)
    {
        var list = names.ToList();

        var blank = list.Count(string.IsNullOrWhiteSpace);
        if (blank > 0)
        {
            throw new DomainValidationException($"配置文件里有 {blank} 个{what}没填名称");
        }

        var duplicates = list
            .GroupBy(n => n, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Count > 0)
        {
            // 重名会让打印机选择、桌台占用、操作员登录都分不清是谁
            throw new DomainValidationException(
                $"配置文件里有重复的{what}：{string.Join("、", duplicates)}");
        }
    }
}

using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using YuPos.Data.Sqlite;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;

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
    bool IsDefault,
    bool IsEnabled,
    string? Remark = null,
    [property: JsonConverter(typeof(LenientStringConverter))] string? CutMode = null);

/// <summary>
/// 宽容读取"可能写成数字的字符串字段"。
/// </summary>
/// <remarks>
/// <b>为什么需要</b>：<c>cutMode</c> 早先是 <c>long</c>（0 全切 / 1 半切），
/// 现场配置文件里就是 <c>"cutMode": 0</c>。现在它是字符串，
/// 直接 <c>JsonSerializer</c> 读到数字会抛 <c>JsonException</c> ——
/// 整个 <c>app-config.json</c> 解析失败 → 回退默认值 → 店主登记的打印机全丢。
/// 所以数字按字符串读（"0"/"1"），语义由 <c>KitchenSlipTemplate.CutMode.Normalize</c> 再收敛。
/// </remarks>
public sealed class LenientStringConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.TryGetInt64(out var number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : null,
            JsonTokenType.True => "1",
            JsonTokenType.False => "0",
            _ => null
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value);
    }
}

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

    /// <summary>桌台 / 操作员 / 打印机名字的长度上限</summary>
    public const int MaxTextLength = 20;

    /// <summary>打印机名上限（Windows 打印机名可以很长，但不需要无限长）</summary>
    public const int MaxPrinterNameLength = 64;

    /// <summary>桌台条数上限</summary>
    public const int MaxTables = 200;

    /// <summary>操作员条数上限</summary>
    public const int MaxOperators = 50;

    /// <summary>打印机条数上限</summary>
    public const int MaxPrinters = 20;

    /// <summary>配置文件路径（走默认目录解析；生产装配请用 <see cref="PathIn"/> 传目录）</summary>
    public static string Path => ConfigFiles.PathOf(FileName);

    /// <summary>指定目录下的配置文件路径</summary>
    public static string PathIn(string directory) => ConfigFiles.Combine(directory, FileName);

    /// <summary>
    /// 全新安装的默认配置：一个「收银员」+ 大厅 12 桌 + 房间 4 间。
    /// </summary>
    /// <remarks>
    /// <b>为什么默认值放在文件层而不是数据库种子</b>：v3 之后 <c>dining_table</c> /
    /// <c>operator</c> 两张表就没了 —— 空库是"用不了"的状态（没桌台无从开台、
    /// 没操作员登录不进去），所以这些默认值必须由配置文件自己给出来。
    /// </remarks>
    public static AppConfigDocument DefaultDocument()
    {
        var tables = new List<TableRow>();
        var id = 1L;

        for (var i = 1; i <= 12; i++)
        {
            tables.Add(new TableRow(
                id++,
                i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                TableArea.Hall,
                i,
                true));
        }

        for (var i = 1; i <= 4; i++)
        {
            tables.Add(new TableRow(id++, $"包间{i}", RoomArea, i, true));
        }

        var operators = new List<OperatorRow>
        {
            new(1, DefaultOperatorName, null, OperatorRole.Cashier, true)
        };

        return new AppConfigDocument(
            AppConfigDocument.CurrentFormat,
            new AppSettings(),
            tables,
            operators,
            []);
    }

    /// <summary>房间区（"房间"是这个程序里叫了很多年的名字，别在这里改成"包间"）</summary>
    private const string RoomArea = "房间";

    /// <summary>操作员默认名（单店最常见的情况：一个人收银，不设口令）</summary>
    public const string DefaultOperatorName = "收银员";

    /// <summary>
    /// 从数据库导出（搬存量用）。
    /// </summary>
    /// <remarks>
    /// <b>表已经不存在时返回默认值，而不是抛错</b>：v3 迁移把 <c>dining_table</c> /
    /// <c>operator</c> / <c>printer</c> 删掉之后，"全新安装"的库里根本没有这三张表 ——
    /// 那时候要靠 <see cref="DefaultDocument"/> 起步。
    /// 先查 <c>sqlite_master</c> 而不是 try/catch，是为了让"表没了"与"查询出错"不混为一谈。
    /// </remarks>
    public static AppConfigDocument FromDatabase(SqliteConnection connection, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(settings);

        var fallback = DefaultDocument();

        IReadOnlyList<TableRow> tables = fallback.Tables;
        IReadOnlyList<OperatorRow> operators = fallback.Operators;
        IReadOnlyList<PrinterRow> printers = [];

        // 这三张表在 v3 已经删了，所以它们**不进** Repositories（那里只留现有的 7 张）：
        // 留着那些仓储等于给"读同一件事"留两条路，读到旧值与配置文件打架。
        if (TableExists(connection, "dining_table"))
        {
            tables = [.. new SqliteRepository<DiningTable>(connection, "dining_table", "id").All()
                .OrderBy(t => t.SortNo)
                .ThenBy(t => t.Id)
                .Select(t => new TableRow(t.Id, t.Name, t.Area, t.SortNo, t.IsEnabled))];
        }

        if (TableExists(connection, "operator"))
        {
            operators = [.. new SqliteRepository<Operator>(connection, "operator", "id").All()
                .OrderBy(o => o.Id)
                .Select(o => new OperatorRow(o.Id, o.Name, o.PwdHash, o.Role, o.IsEnabled))];
        }

        if (TableExists(connection, "printer"))
        {
            printers = [.. new SqliteRepository<Printer>(connection, "printer", "id").All()
                .OrderBy(p => p.Id)
                .Select(p => new PrinterRow(
                    p.Id, p.Name, p.Usage, p.PaperCols, p.IsDefault, p.IsEnabled, p.Remark, p.CutMode))];
        }

        return new AppConfigDocument(AppConfigDocument.CurrentFormat, settings, tables, operators, printers);
    }

    /// <summary>文件行 → 领域实体（操作员）</summary>
    /// <remarks>
    /// 文件里不存登录时间与创建时间，所以 <c>CreatedAt</c> 留空、
    /// <c>LastLoginAt</c> 恒为 null —— 界面上本来也不展示它们。
    /// </remarks>
    public static Operator ToEntity(OperatorRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        PwdHash = row.PwdHash,
        Role = row.Role,
        IsEnabled = row.IsEnabled,
        CreatedAt = string.Empty
    };

    /// <summary>文件行 → 领域实体（打印机）</summary>
    public static Printer ToEntity(PrinterRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        Usage = row.Usage,
        PaperCols = row.PaperCols,
        IsDefault = row.IsDefault,
        IsEnabled = row.IsEnabled,
        Remark = row.Remark,
        CutMode = row.CutMode,
        CreatedAt = string.Empty
    };

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        command.Parameters.AddWithValue("$name", table);

        return command.ExecuteScalar() is not null;
    }

    /// <summary>序列化成文件内容</summary>
    public static string Serialize(AppConfigDocument document) =>
        JsonSerializer.Serialize(document, ConfigFiles.Json);

    /// <summary>
    /// 解析并校验。
    /// </summary>
    /// <param name="json">文件内容</param>
    /// <param name="path">文件路径，只用于把报错指到具体文件上（可空）</param>
    /// <exception cref="DomainValidationException">
    /// 格式版本不认识、桌台/操作员/打印机重名或重号、缺名称 —— 一律拒绝，现有配置不动。
    /// </exception>
    public static AppConfigDocument Parse(string json, string? path = null)
    {
        var where = string.IsNullOrWhiteSpace(path) ? string.Empty : $"（文件：{path}）";

        AppConfigDocument? document;

        try
        {
            document = JsonSerializer.Deserialize<AppConfigDocument>(json, ConfigFiles.Json);
        }
        catch (JsonException ex)
        {
            throw new DomainValidationException($"配置文件不是合法的 JSON{where}：{ex.Message}");
        }

        if (document is null)
        {
            throw new DomainValidationException($"配置文件是空的{where}");
        }

        if (document.Format > AppConfigDocument.CurrentFormat)
        {
            throw new DomainValidationException(
                $"配置文件格式版本 {document.Format} 高于本程序支持的 {AppConfigDocument.CurrentFormat}，请升级程序{where}");
        }

        if (document.Format <= 0)
        {
            throw new DomainValidationException($"配置文件格式版本 {document.Format} 不合法（应 ≥ 1）{where}");
        }

        if (document.Settings is null)
        {
            throw new DomainValidationException($"配置文件缺少 settings（店内设置）{where}");
        }

        // **至少一个启用的操作员**：一个都没有时 SignIn 会抛"没有可用的操作员，
        // 请删除数据库文件"—— 而操作员在配置文件里，删库毫无作用，
        // 现场就变成"进不去设置页、也没法自助恢复"的死锁。
        // 界面上的删除/停用有守门，导入这条路原来完全没有。
        if (!document.Operators.Any(o => o.IsEnabled))
        {
            throw new DomainValidationException(
                $"配置文件里没有一个启用的操作员 —— 导进去之后谁也登不进来了{where}");
        }

        // 桌名统一走 TableNumber.Normalize：它拦空格与超长（≤8 字）。
        // 桌台管理页新增时只 Trim 并允许 20 字，于是"建得出来、点开台报错"，
        // 那张桌永远开不了台 —— 同一个概念不能有两套规则。
        foreach (var table in document.Tables)
        {
            try
            {
                var normalized = TableNumber.Normalize(table.Name);

                if (normalized is null)
                {
                    throw new DomainValidationException($"桌台 id {table.Id} 没有名字{where}");
                }
            }
            catch (DomainValidationException ex)
            {
                throw new DomainValidationException($"桌台「{table.Name}」不合法：{ex.Message}{where}", ex);
            }

            if (table.Area.Length > MaxTextLength)
            {
                throw new DomainValidationException($"桌台「{table.Name}」的区域名太长{where}");
            }
        }

        foreach (var op in document.Operators)
        {
            if (op.Name.Trim().Length > MaxTextLength)
            {
                throw new DomainValidationException($"操作员名字太长（{op.Name}）{where}");
            }

            // 不认识的角色会让所有基于角色的判断静默退化成默认值
            if (!string.Equals(op.Role, OperatorRole.Cashier, StringComparison.Ordinal) &&
                !string.Equals(op.Role, OperatorRole.Manager, StringComparison.Ordinal))
            {
                throw new DomainValidationException(
                    $"操作员「{op.Name}」的角色「{op.Role}」不认识（只能是 cashier / manager）{where}");
            }
        }

        foreach (var printer in document.Printers)
        {
            if (printer.Name.Trim().Length > MaxPrinterNameLength)
            {
                throw new DomainValidationException($"打印机名字太长（{printer.Name}）{where}");
            }
        }

        // 条数上限：导入一个大文件会让界面在 UI 线程上长时间卡死
        if (document.Tables.Count > MaxTables ||
            document.Operators.Count > MaxOperators ||
            document.Printers.Count > MaxPrinters)
        {
            throw new DomainValidationException(
                $"配置条目过多（桌台 {document.Tables.Count}/{MaxTables}、"
                + $"操作员 {document.Operators.Count}/{MaxOperators}、"
                + $"打印机 {document.Printers.Count}/{MaxPrinters}）{where}");
        }

        RequireUnique(document.Tables.Select(t => t.Name), "桌台", where);
        RequireUnique(document.Operators.Select(o => o.Name), "操作员", where);

        // 打印机按 (名称 + 用途) 唯一：同一台 Windows 打印机**允许**登记两次
        // （一次小票机、一次厨房机）—— 只有一个出口的小店常见这种做法
        RequireUniquePrinterKeys(document.Printers, where);

        // 撞号会让单据挂到错的桌/人上，比"必须手改"严重得多
        RequireUniqueIds(document.Tables.Select(t => t.Id), "桌台", where);
        RequireUniqueIds(document.Operators.Select(o => o.Id), "操作员", where);
        RequireUniqueIds(document.Printers.Select(p => p.Id), "打印机", where);

        return document;
    }

    /// <summary>写入配置文件（原子写 + 留备份）</summary>
    /// <remarks>
    /// 备份前先确认旧文件**解析得动**：把一份坏文件复制成 <c>.bak</c>，
    /// 等于让"主文件坏了就回退最近备份"这条路也一起坏掉。
    /// </remarks>
    public static void Save(string directory, AppConfigDocument document, string stamp) =>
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
    /// 读取配置文件；不存在时**从数据库导出一次**并落盘。
    /// </summary>
    public static AppConfigDocument LoadOrCreateFromDatabase(
        SqliteConnection connection,
        AppSettings settings,
        string directory,
        string stamp)
    {
        var path = PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var exported = FromDatabase(connection, settings);

            Save(directory, exported, stamp);

            return exported;
        }

        return Parse(raw);
    }

    private static void RequireUnique(IEnumerable<string> names, string what, string where)
    {
        var list = names.ToList();

        var blank = list.Count(string.IsNullOrWhiteSpace);
        if (blank > 0)
        {
            throw new DomainValidationException($"配置文件里有 {blank} 个{what}没填名称{where}");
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
                $"配置文件里有重复的{what}：{string.Join("、", duplicates)}{where}");
        }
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
            throw new DomainValidationException(
                $"配置文件里{what} id 重复：{string.Join("、", duplicates)}{where}");
        }
    }

    /// <summary>
    /// 打印机按 (名称, 用途) 唯一 —— 同一台 Windows 打印机可以登记两次（小票 + 厨房）。
    /// </summary>
    private static void RequireUniquePrinterKeys(IReadOnlyList<PrinterRow> printers, string where)
    {
        var blank = printers.Count(p => string.IsNullOrWhiteSpace(p.Name));
        if (blank > 0)
        {
            throw new DomainValidationException($"配置文件里有 {blank} 台打印机没填名称{where}");
        }

        var duplicates = printers
            .GroupBy(p => (p.Name, p.Usage))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Name}（{g.Key.Usage}）")
            .ToList();

        if (duplicates.Count > 0)
        {
            throw new DomainValidationException(
                $"配置文件里有重复的打印机：{string.Join("、", duplicates)}{where}");
        }
    }
}

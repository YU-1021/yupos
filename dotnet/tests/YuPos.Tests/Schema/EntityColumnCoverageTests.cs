using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 实体属性与数据库列的**双向完整性**校验。
///
/// <para>这是 P1 里最有价值的一道守卫，因为它把"实体与表结构漂移"这类
/// 只有跑到现场才会暴露的问题，提前到每次构建：</para>
/// <list type="bullet">
///   <item>表新增了列但实体没加 → 该列永远读不到（如新增的审计字段默默丢数据）；</item>
///   <item>实体加了属性但表没有该列 → 写入时报错，或者更糟：被 RowMapper 静默跳过；</item>
///   <item>新增了表但忘了在 <see cref="Tables"/> 登记 → 整套仓储都没有它。</item>
/// </list>
///
/// <para>列名由 <see cref="ColumnConvention"/> 从属性名推导，
/// 所以连"属性名拼错导致映射到不存在的列"也能查出来。</para>
/// </summary>
public class EntityColumnCoverageTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(),
        $"yupos-coverage-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        // 连接池会持有文件句柄，删临时库前先清池（详见 SchemaReplicationTests 的说明）
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var file = _tempDbPath + suffix;
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task 每个实体的属性都必须与表列一一对应()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        var problems = new StringBuilder();

        foreach (var spec in Tables.All)
        {
            var tableColumns = ReadTableColumns(connection, spec.Table);
            var entityColumns = ColumnConvention.ColumnNamesOf(spec.EntityType);

            var missingInEntity = tableColumns.Except(entityColumns, StringComparer.Ordinal).OrderBy(x => x).ToArray();
            var missingInTable = entityColumns.Except(tableColumns, StringComparer.Ordinal).OrderBy(x => x).ToArray();

            if (missingInEntity.Length > 0)
            {
                problems.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{spec.Table}] 表里有这些列，但 {spec.EntityType.Name} 没有对应属性：{string.Join(", ", missingInEntity)}"));
                problems.AppendLine("    → 这些列的数据会被永久忽略，请给实体补上属性。");
            }

            if (missingInTable.Length > 0)
            {
                problems.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{spec.Table}] {spec.EntityType.Name} 有这些属性，但表里没有对应列：{string.Join(", ", missingInTable)}"));
                problems.AppendLine("    → 检查属性名拼写，或补一个迁移加列。");
            }
        }

        Assert.True(problems.Length == 0, $"实体与表结构不一致：\n{problems}");
    }

    /// <summary>
    /// 库里的表必须全部在 <see cref="Tables"/> 登记过。
    /// 否则新增的表不会被任何仓储覆盖，而这种遗漏不会自己冒出来。
    /// </summary>
    [Fact]
    public async Task 库里的每张表都必须在Tables登记()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        var actualTables = ReadAllTables(connection);
        var registered = Tables.All.Select(t => t.Table).ToHashSet(StringComparer.Ordinal);

        var unregistered = actualTables.Except(registered, StringComparer.Ordinal).OrderBy(x => x).ToArray();
        var registeredButMissing = registered.Except(actualTables, StringComparer.Ordinal).OrderBy(x => x).ToArray();

        Assert.True(
            unregistered.Length == 0,
            $"这些表在库里存在但未登记到 Tables：{string.Join(", ", unregistered)}");

        Assert.True(
            registeredButMissing.Length == 0,
            $"这些表登记了但库里不存在（迁移漏了？）：{string.Join(", ", registeredButMissing)}");

        Assert.Equal(13, actualTables.Count);
    }

    /// <summary>
    /// 主键列必须真实存在于对应表里 ——
    /// 填错主键名的后果是仓储所有按主键的操作都指向不存在的列。
    /// </summary>
    [Fact]
    public async Task 每个TableSpec的主键列都必须存在于表中()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        foreach (var spec in Tables.All)
        {
            var columns = ReadTableColumns(connection, spec.Table);
            Assert.True(
                columns.Contains(spec.KeyColumn),
                $"{spec.Table} 的主键列 {spec.KeyColumn} 不存在。实际列：{string.Join(", ", columns)}");
        }
    }

    /// <summary>列名约定本身的用例：确认推导规则符合预期</summary>
    [Theory]
    [InlineData("Id", "id")]
    [InlineData("OrderNo", "order_no")]
    [InlineData("TotalCent", "total_cent")]
    [InlineData("HttpStatus", "http_status")]
    [InlineData("CostMs", "cost_ms")]
    [InlineData("AuthCodeTail", "auth_code_tail")]
    [InlineData("ItemsJson", "items_json")]
    [InlineData("PwdHash", "pwd_hash")]
    [InlineData("IsDefault", "is_default")]
    public void 属性名到列名的推导规则(string propertyName, string expectedColumn) =>
        Assert.Equal(expectedColumn, ColumnConvention.ToColumn(propertyName));

    private static HashSet<string> ReadTableColumns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = command.ExecuteReader();

        var columns = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            columns.Add(System.Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return columns;
    }

    private static List<string> ReadAllTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT name FROM sqlite_master
             WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
             ORDER BY name;
            """;
        using var reader = command.ExecuteReader();

        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(System.Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return tables;
    }
}

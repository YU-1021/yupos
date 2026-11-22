using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 数据库结构守卫。
///
/// <para>
/// <b>盯的是什么</b>：结构是"看不见的契约"。少一列、索引名写错、默认值变了，
/// 程序往往照跑不误，但升级路径、历史数据、报表会开始出问题，而且现场才暴露。
/// 所以这里把"空库迁移后的结构"快照下来做逐行比对。
/// </para>
///
/// <para>
/// <b>2026-11-01 起基准由 C# 自己生成</b>：原先比对的是"旧版 Node 迁移的结果"
/// （用来证明两版结构一致）。旧版已不再使用，那批夹具随之删除；
/// 现在基准 = 当前 C# 迁移在空库上产出的结构，
/// 用 <c>UPDATE_SCHEMA_BASELINE=1 dotnet test</c> 更新。
/// </para>
/// </summary>
public class SchemaBaselineTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(),
        $"yupos-schema-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        // 连接池会一直占着文件句柄，先清池再删临时库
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

    private SqliteConnection MigrateFresh()
    {
        var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);
        return connection;
    }

    [Fact]
    public async Task 空库迁移后结构与基准一致()
    {
        await using var connection = MigrateFresh();

        // 快照 = 结构（table_info 视角）+ 原始 DDL（sqlite_master 视角）。
        // 后者才能看见 CHECK 约束 —— 前者看不见，等于给"约束被删了"留了盲区。
        var snapshot = SchemaSnapshot.Capture(connection)
            + "\n"
            + SchemaSnapshot.CaptureDdl(connection);

        if (SchemaBaseline.Verify(snapshot))
        {
            // 更新模式：本次只写基准，不比对
            return;
        }

        Assert.Equal(Migrations.LatestVersion, DatabaseMigrator.GetSchemaVersion(connection));
    }

    [Fact]
    public async Task 空库迁移后版本号等于最新版本()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        var result = DatabaseMigrator.Migrate(connection);

        Assert.Equal(0, result.From);
        Assert.Equal(Migrations.LatestVersion, result.To);
        Assert.True(result.Changed);

        // 空库要把**全部**迁移依次跑完（不是"只有一份基线"——
        // v2 起结构改动以追加迁移的方式做，这条断言随之放宽）
        Assert.Equal(Migrations.All.Count, result.Applied.Count);
        // Applied 是"跑过哪些迁移"的可读记录（字符串），不是 Migration 对象；
        // 用条数 + 版本号两道断言足够，不必去解析字符串
        Assert.Contains(
            result.Applied,
            applied => applied.Contains(Migrations.All[^1].Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task 重复迁移应幂等()
    {
        await using var connection = MigrateFresh();

        var second = DatabaseMigrator.Migrate(connection);

        Assert.False(second.Changed);
        Assert.Empty(second.Applied);
        Assert.Equal(Migrations.LatestVersion, second.To);
    }

    /// <summary>
    /// 库版本高于程序支持时必须拒绝启动。
    /// </summary>
    /// <remarks>
    /// 低版本程序不理解新列，继续读写会产生难查的失败，比直接报错糟得多。
    /// 尤其重要：旧谱系的库是 v6，而新基线是 v1 —— 如果不拦，
    /// 程序会把一个 v6 的旧库当成"已经是最新"，然后在缺列的表上乱写。
    /// </remarks>
    [Fact]
    public async Task 库版本高于程序支持时必须拒绝()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        await using (var bump = connection.CreateCommand())
        {
            bump.CommandText = "PRAGMA user_version = 99;";
            bump.ExecuteNonQuery();
        }

        var ex = Assert.Throws<InvalidOperationException>(() => DatabaseMigrator.Migrate(connection));
        Assert.Contains("v99", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 旧谱系的库必须被明确拒绝，且提示里要给出可操作的处置办法。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 真实会遇到的场景：用户机器上还留着旧版（Node）建的库。
    /// 报错要能让人知道"删掉它重建"或"用 --reset-db"，而不是一句版本不符。
    /// </para>
    /// <para>
    /// <b>版本号会撞车</b>：旧谱系标的是 v6，而本程序现在自己也走到 v6 了，
    /// 光比版本号会把旧库当成"已经是最新"。所以判据改成看结构
    /// （旧库有 <c>dish</c>/<c>category</c>，且没有 <c>order_seq</c>）。
    /// 反向验证点：把 <c>LooksLikeForeignLineage</c> 的判断删掉，本用例必红。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task 旧谱系的v6库被明确拒绝并给出处置办法()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);

        // 造一份"旧谱系"：user_version = 6（与本程序当前版本相同），但结构是旧的
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE dish (id INTEGER PRIMARY KEY, name TEXT);
                CREATE TABLE category (id INTEGER PRIMARY KEY, name TEXT);
                PRAGMA user_version = 6;
                """;
            create.ExecuteNonQuery();
        }

        var ex = Assert.Throws<InvalidOperationException>(() => DatabaseMigrator.Migrate(connection));

        Assert.Contains("旧版程序", ex.Message, StringComparison.Ordinal);
        Assert.Contains("--reset-db", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>表数量与索引数量钉住：增删表必须是有意识的动作。</summary>
    /// <remarks>
    /// v3 之后只剩 7 张与生意有关的表（配置全部搬进 menu.json / app-config.json）。
    /// 数字变了就说明结构动过 —— 那必须是一次有意识的改动，不是顺手加的。
    /// </remarks>
    [Fact]
    public async Task 表与索引数量符合预期()
    {
        await using var connection = MigrateFresh();

        Assert.Equal(7, CountObjects(connection, "table"));

        // 18 = v1~v3 的 17 条 + v4 的 ix_item_dish（dish_id 在 v2 摘掉外键后没了自动索引）
        Assert.Equal(18, CountObjects(connection, "index"));
    }

    /// <summary>v3 之后配置表必须真的不在了（否则就是"两张嘴说同一件事"）。</summary>
    [Theory]
    [InlineData("category")]
    [InlineData("dish")]
    [InlineData("category_printer")]
    [InlineData("dining_table")]
    [InlineData("operator")]
    [InlineData("printer")]
    [InlineData("setting")]
    public async Task 配置表已经不在数据库里(string table)
    {
        await using var connection = MigrateFresh();

        Assert.False(TableExists(connection, table));
    }

    /// <summary>明细要记录下单时的单位快照（小票上的"数量（一斤）"靠它）。</summary>
    [Fact]
    public async Task 明细必须有单位快照列()
    {
        await using var connection = MigrateFresh();

        Assert.True(ColumnExists(connection, "order_item", "unit"));
    }

    /// <summary>
    /// 枚举列的 CHECK 约束必须真的在拦。
    /// </summary>
    /// <remarks>
    /// 加了 CHECK 却没人验证，等于没加 —— 万一写错了列名或取值，
    /// 约束会静默失效，而"状态值写错"正是最难查的一类脏数据。
    /// </remarks>
    [Theory]
    [InlineData("order", "status", "'WRONG'")]
    [InlineData("order_item", "change_type", "'WRONG'")]
    [InlineData("pay_transaction", "status", "'WRONG'")]
    public async Task 枚举列的非法取值必须被拒绝(string table, string column, string badValue)
    {
        await using var connection = MigrateFresh();

        await using var command = connection.CreateCommand();
        command.CommandText = BuildInsert(table, column, badValue);

        var ex = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Contains("CHECK", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>构造一条只填必填列、并把目标枚举列写成非法值的 INSERT</summary>
    private static string BuildInsert(string table, string column, string badValue) => table switch
    {
        "order" =>
            $"""
             INSERT INTO "order" (order_no, {column}, created_at)
             VALUES ('T-1', {badValue}, '2026-11-01 10:00:00');
             """,
        "order_item" =>
            $"""
             INSERT INTO "order" (order_no, created_at) VALUES ('T-2', '2026-11-01 10:00:00');
             INSERT INTO order_item (order_id, dish_name, price_cent, amount_cent, {column}, created_at)
             VALUES (last_insert_rowid(), '测试菜', 100, 100, {badValue}, '2026-11-01 10:00:00');
             """,
        "pay_transaction" =>
            $"""
             INSERT INTO "order" (order_no, created_at) VALUES ('T-3', '2026-11-01 10:00:00');
             INSERT INTO pay_transaction (order_id, pay_no, method, amount_cent, {column}, created_at)
             VALUES (last_insert_rowid(), 'P1', 'CASH', 100, {badValue}, '2026-11-01 10:00:00');
             """,
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, "没有为该表准备测试语句")
    };

    private static bool TableExists(SqliteConnection connection, string table) =>
        Scalar(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}';") > 0;

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static long CountObjects(SqliteConnection connection, string type) =>
        Scalar(
            connection,
            $"SELECT COUNT(*) FROM sqlite_master WHERE type='{type}' AND name NOT LIKE 'sqlite_%';");

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}

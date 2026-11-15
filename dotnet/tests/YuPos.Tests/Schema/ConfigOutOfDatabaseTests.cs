using Microsoft.Data.Sqlite;
using YuPos.Data.Files;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// v3 的守门用例：配置搬出数据库之后，库只剩 7 张表，而历史订单一行不丢。
/// </summary>
/// <remarks>
/// <para><b>为什么要在 v2 库上验，而不是只验新库</b>：现场的库都是 v1/v2 升上来的。
/// 只验"新库结构对"会让迁移里那些"重建 5 表 / 删 7 表"的语句完全没被测到 ——
/// 而那正是最容易写错、错了又最难回退的部分。</para>
/// </remarks>
public class ConfigOutOfDatabaseTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-v3-{Guid.NewGuid():N}");

    public ConfigOutOfDatabaseTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 升到v3后只剩7张表且历史订单一行不丢()
    {
        using var connection = SqliteDatabaseFactory.OpenReadWrite(Path.Combine(_dir, "v2.db"));

        DatabaseMigrator.MigrateTo(connection, 2);
        SeedV2(connection);

        var ordersBefore = Count(connection, "order");
        var itemsBefore = Count(connection, "order_item");

        DatabaseMigrator.Migrate(connection);

        // 升到最新版本（v4 只加约束与索引，表数不变）
        Assert.Equal(Migrations.LatestVersion, DatabaseMigrator.GetSchemaVersion(connection));

        // 只剩 7 张表
        Assert.Equal(7, CountSource(connection, "table"));

        // 历史一行不丢
        Assert.Equal(ordersBefore, Count(connection, "order"));
        Assert.Equal(itemsBefore, Count(connection, "order_item"));
        Assert.Equal(1, Count(connection, "pay_transaction"));
        Assert.Equal(1, Count(connection, "print_log"));
        Assert.Equal(1, Count(connection, "print_ticket"));

        // 12 个业务索引还在（退菜追溯要按 ref_item_id 查）
        foreach (var index in new[]
        {
            "ix_order_created", "ix_order_created_status", "ix_order_status",
            "ix_order_status_created", "ix_order_table",
            "ix_item_order", "ix_item_change_type", "ix_item_ref",
            "ix_tx_order", "ix_tx_out_trade_no", "ix_tx_status",
            "ix_printlog_created", "ix_printlog_order",
            "ix_ticket_order", "ix_ticket_status"
        })
        {
            Assert.True(IndexExists(connection, index), $"索引丢了：{index}");
        }

        Assert.Empty(Query(connection, "PRAGMA foreign_key_check;"));
    }

    [Fact]
    public void 升到v3后经手人不再是外键()
    {
        using var connection = SqliteDatabaseFactory.OpenReadWrite(Path.Combine(_dir, "fk.db"));

        DatabaseMigrator.MigrateTo(connection, 2);
        SeedV2(connection);

        // v2 上：指向不存在的操作员必须被拦住
        Assert.Throws<SqliteException>(() => Exec(connection, """
            INSERT INTO "order" (order_no, table_no, operator_id, created_at)
            VALUES ('T-999', '6', 999, '2026-11-15 10:00:00');
            """));

        DatabaseMigrator.Migrate(connection);

        // v3 上：同样一条能过 —— order.operator_id 只是"当时是谁"的快照
        Exec(connection, """
            INSERT INTO "order" (order_no, table_no, operator_id, created_at)
            VALUES ('T-999', '6', 999, '2026-11-15 10:00:00');
            """);

        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM \"order\" WHERE order_no = 'T-999';"));
    }

    [Fact]
    public void 配置文件与菜单的默认值足以让空库开门()
    {
        var config = AppConfigFile.DefaultDocument();

        Assert.Equal(16, config.Tables.Count);           // 大厅 12 + 房间 4
        Assert.Single(config.Operators);                  // 一个收银员
        Assert.Equal("收银员", config.Operators[0].Name);
        Assert.Empty(config.Printers);

        var menu = MenuFile.DefaultDocument();

        Assert.Equal(4, menu.Categories.Count);
        Assert.Equal(10, menu.Dishes.Count);
        Assert.Equal("小炒肉", menu.Dishes[0].Name);
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    /// <summary>造一个有真实数据的 v2 库（订单 + 明细 + 支付 + 打印）</summary>
    private static void SeedV2(SqliteConnection connection)
    {
        // v2 上 order_item.dish_id 还是硬外键，先放一个分类与菜品
        Exec(connection, "INSERT INTO category (id, name, sort_no, is_enabled, created_at) VALUES (1, '热菜', 1, 1, '2026-11-15 09:00:00');");
        Exec(connection, "INSERT INTO dish (id, category_id, name, price_cent, unit, print_kitchen, is_enabled, sort_no, created_at) VALUES (42, 1, '小炒肉', 2800, '份', 1, 1, 1, '2026-11-15 09:00:00');");
        Exec(connection, "INSERT INTO operator (id, name, role, is_enabled, created_at) VALUES (1, '收银员', 'cashier', 1, '2026-11-15 09:00:00');");
        Exec(connection, "INSERT INTO printer (id, name, usage, paper_cols, is_default, is_enabled, created_at) VALUES (1, '厨房机', 'kitchen', 32, 1, 1, '2026-11-15 09:00:00');");

        Exec(connection, """
            INSERT INTO "order" (id, order_no, table_no, total_cent, paid_cent, status, operator_id, created_at)
            VALUES (1, 'Y20261115-0001', '6', 2800, 2800, 'PAID', 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO order_item
                (id, order_id, dish_id, dish_name, price_cent, qty, amount_cent, unit, changed_by, created_at)
            VALUES (1, 1, 42, '小炒肉', 2800, 1, 2800, '份', 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO pay_transaction (id, order_id, pay_no, method, amount_cent, status, operator_id, created_at)
            VALUES (1, 1, 'P-1', 'CASH', 2800, 'SUCCESS', 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO print_log (id, order_id, job_type, printer_id, printer_name, status, operator_id, created_at)
            VALUES (1, 1, 'kitchen', 1, '厨房机', 'SUCCESS', 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO print_ticket (id, order_id, ticket_no, ticket_type, printer_id, printer_name, operator_id, created_at)
            VALUES (1, 1, 'K-1', 'NORMAL', 1, '厨房机', 1, '2026-11-15 09:00:00');
            """);
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static long Count(SqliteConnection connection, string table) =>
        Convert.ToInt64(Scalar(connection, $"SELECT COUNT(*) FROM \"{table}\";"), System.Globalization.CultureInfo.InvariantCulture);

    private static long CountSource(SqliteConnection connection, string type) =>
        Convert.ToInt64(
            Scalar(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type='{type}' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '%_v3';"),
            System.Globalization.CultureInfo.InvariantCulture);

    private static bool IndexExists(SqliteConnection connection, string name) =>
        Convert.ToInt64(
            Scalar(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='{name}';"),
            System.Globalization.CultureInfo.InvariantCulture) > 0;

    private static List<string?[]> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var rows = new List<string?[]>();

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i)
                    ? null
                    : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
            }

            rows.Add(row);
        }

        return rows;
    }
}

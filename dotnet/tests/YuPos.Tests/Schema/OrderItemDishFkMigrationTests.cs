using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// v2 迁移：<c>order_item.dish_id</c> 去掉指向 <c>dish</c> 表的外键。
///
/// <para>
/// <b>为什么这条必须验到"迁移前后都试一次插入"</b>：外键在 v1 上拦得住，
/// 在 v2 上放得开 —— 只验一边都说明不了问题（v1 拦不住可能是库没开外键，
/// v2 放得开也可能是外键开关被关了）。所以本用例先在 v1 上插入一条指向
/// 不存在菜品的明细，断言它<b>报错</b>；升级后同样一条插入必须<b>成功</b>。
/// </para>
/// </summary>
public class OrderItemDishFkMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-mig-{Guid.NewGuid():N}");

    public OrderItemDishFkMigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        // 连接池会一直占着文件句柄：不清池就删不掉临时库（WAL 尤其明显）
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 升到v2后明细一行不丢且dish外键消失()
    {
        var file = Path.Combine(_dir, "v1.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);

        DatabaseMigrator.MigrateTo(connection, 1);
        Assert.Equal(1, DatabaseMigrator.GetSchemaVersion(connection));

        SeedV1(connection);

        // v1：菜单只存在于库，dish_id 是硬外键 —— 指向不存在的菜必须失败
        Assert.Throws<SqliteException>(() => InsertItem(connection, itemId: 2, dishId: 999));
        Assert.Equal(1, Count(connection, "order_item"));

        // 显式停在 v2：Migrate() 现在会一路升到 v3，v2 的验收就无从谈起
        DatabaseMigrator.MigrateTo(connection, 2);

        Assert.Equal(2, DatabaseMigrator.GetSchemaVersion(connection));

        // 原有明细完好（含菜名与金额快照）
        Assert.Equal(1, Count(connection, "order_item"));
        Assert.Equal(2800L, Scalar(connection, "SELECT price_cent FROM order_item WHERE id = 1;"));
        Assert.Equal("小炒肉", Convert.ToString(
            Scalar(connection, "SELECT dish_name FROM order_item WHERE id = 1;"),
            System.Globalization.CultureInfo.InvariantCulture));

        // v2：同一条插入现在能过（菜单里手写的菜不在 dish 表里，是常态）
        InsertItem(connection, itemId: 2, dishId: 999);
        Assert.Equal(2, Count(connection, "order_item"));

        // 没有留下任何外键违规
        Assert.Empty(Query(connection, "PRAGMA foreign_key_check;"));

        // dish 外键确实没了，其它外键（订单 / 自引用 / 经手人）都还在
        var fkTables = ForeignKeyTables(connection, "order_item");
        Assert.DoesNotContain("dish", fkTables);
        Assert.Contains("order", fkTables);
        Assert.Contains("order_item", fkTables);

        // 索引重建齐全（退菜追溯要按 ref_item_id 查）
        var indexes = Query(connection, "PRAGMA index_list(order_item);")
            .Select(row => Convert.ToString(row[1], System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        Assert.Contains("ix_item_order", indexes);
        Assert.Contains("ix_item_change_type", indexes);
        Assert.Contains("ix_item_ref", indexes);
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    /// <summary>造一个最小可用的 v1 库：一个分类、一道菜、一个人、一张单、一条明细</summary>
    private static void SeedV1(SqliteConnection connection)
    {
        Exec(connection, """
            INSERT INTO category (id, name, sort_no, is_enabled, created_at)
            VALUES (1, '热菜', 1, 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO dish (id, category_id, name, price_cent, unit, print_kitchen, is_enabled, sort_no, created_at)
            VALUES (1, 1, '小炒肉', 2800, '份', 1, 1, 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO operator (id, name, role, is_enabled, created_at)
            VALUES (1, '收银员', 'cashier', 1, '2026-11-15 09:00:00');
            """);

        Exec(connection, """
            INSERT INTO "order" (id, order_no, table_no, total_cent, paid_cent, status, operator_id, created_at)
            VALUES (1, 'A-0001', '6', 2800, 0, 'PENDING', 1, '2026-11-15 09:00:00');
            """);

        InsertItem(connection, itemId: 1, dishId: 1);
    }

    private static void InsertItem(SqliteConnection connection, long itemId, long dishId) =>
        Exec(connection, $"""
            INSERT INTO order_item
                (id, order_id, dish_id, dish_name, price_cent, qty, amount_cent, unit, created_at)
            VALUES ({itemId}, 1, {dishId}, '小炒肉', 2800, 1, 2800, '份', '2026-11-15 09:00:00');
            """);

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
        Convert.ToInt64(Scalar(connection, $"SELECT COUNT(*) FROM {table};"), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>跑一条返回结果集的 PRAGMA，返回每个值的字符串形式</summary>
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

    /// <summary>某个表还引用着哪些表（外键目标表名）</summary>
    private static List<string> ForeignKeyTables(SqliteConnection connection, string table) =>
        [.. Query(connection, $"PRAGMA foreign_key_list({table});")
            .Select(row => row[2])
            .OfType<string>()];
}

using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// v4 的守门用例：金额与数量"不许为负"是库里的事，不只是代码的事。
/// </summary>
/// <remarks>
/// <para>
/// 这些列原来<b>一个约束都没有</b>。任何一处计算 bug、任何一次手工改库，
/// 负数金额都会一路进日报与对账，而那种错"看起来都能读，就是不对"。
/// </para>
/// <para>
/// 反向验证点：把 M004 里任一 <c>CHECK (... >= 0)</c> 删掉，对应用例必红。
/// </para>
/// </remarks>
public class MoneyGuardsMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yupos-v4-" + Guid.NewGuid().ToString("N"));

    public MoneyGuardsMigrationTests() => Directory.CreateDirectory(_dir);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "测试清理：临时目录删不掉不该让测试失败。")]
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch
        {
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// **v3 升到 v4 之后：数据一行不丢，全列更新也不撞约束。**
    /// </summary>
    /// <remarks>
    /// <para>
    /// 全列更新容易踩的坑：历史行里可能有 <c>pay_method = 'WX_STATIC_MANUAL'</c>
    /// （顾客扫店内静态码 + 人工确认），而 v3 的 CHECK 不许存它。
    /// 把 CHECK 原样搬到新表，那一行就永远改不了 —— 连加菜都会失败。
    /// 所以 v4 的 CHECK 必须认这个历史值（见"v4允许写入历史支付方式"）。
    /// </para>
    /// <para>
    /// 注意：这份数据在 **v3 上只能用 `CASH` 造**，因为 v3 的 CHECK 本来就拒收
    /// `WX_STATIC_MANUAL`。现场出现那种历史行，只可能来自更早的版本或手工导入 ——
    /// 这正是要给 CHECK 补上它的原因。
    /// </para>
    /// </remarks>
    [Fact]
    public void 升到v4后数据不丢且整行更新不撞约束()
    {
        var file = Path.Combine(_dir, "v3.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);

        // 造一个"停在 v3 的现场库"
        DatabaseMigrator.MigrateTo(connection, 3);
        Seed(connection);

        var ordersBefore = Count(connection, "\"order\"");
        var itemsBefore = Count(connection, "order_item");
        var paidBefore = Sum(connection, "\"order\"", "paid_cent");

        // 升级到最新（v5：v4 加约束，v5 加 discount_cent）
        DatabaseMigrator.Migrate(connection);

        Assert.Equal(Migrations.LatestVersion, DatabaseMigrator.GetSchemaVersion(connection));
        Assert.Equal(ordersBefore, Count(connection, "\"order\""));
        Assert.Equal(itemsBefore, Count(connection, "order_item"));
        Assert.Equal(paidBefore, Sum(connection, "\"order\"", "paid_cent"));

        // 整行更新（OrderService 是整列 SET 的写法）不能撞 CHECK
        Exec(connection, """
            UPDATE "order"
               SET people_count = 3, remark = '改一下', updated_at = '2026-11-15 12:00:00'
             WHERE id = 1;
            """);

        Assert.Equal(1, Count(connection, "\"order\"", "people_count = 3"));
    }

    [Theory]
    [InlineData("\"order\"", "total_cent")]
    [InlineData("\"order\"", "paid_cent")]
    public void 订单金额不许为负(string table, string column)
    {
        using var connection = FreshV4();
        Seed(connection);

        var ex = Assert.Throws<SqliteException>(() =>
            Exec(connection, $"UPDATE {table} SET {column} = -1 WHERE id = 1;"));

        Assert.Contains("CHECK constraint failed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("price_cent")]
    [InlineData("qty")]
    [InlineData("amount_cent")]
    [InlineData("change_qty")]
    public void 明细金额与退菜数量不许为负(string column)
    {
        using var connection = FreshV4();
        Seed(connection);

        var ex = Assert.Throws<SqliteException>(() =>
            Exec(connection, $"UPDATE order_item SET {column} = -1 WHERE id = 1;"));

        Assert.Contains("CHECK constraint failed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 支付金额不许为负()
    {
        using var connection = FreshV4();
        Seed(connection);

        var ex = Assert.Throws<SqliteException>(() =>
            Exec(connection, "UPDATE pay_transaction SET amount_cent = -1 WHERE id = 1;"));

        Assert.Contains("CHECK constraint failed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>v4 之后**可以**写入历史支付方式（v3 时这条会被 CHECK 挡住）。</summary>
    [Fact]
    public void v4允许写入历史支付方式()
    {
        using var connection = FreshV4();
        Seed(connection);

        Exec(connection, """
            UPDATE pay_transaction SET method = 'WX_STATIC_MANUAL' WHERE id = 1;
            """);

        Assert.Equal(1, Count(connection, "pay_transaction", "method = 'WX_STATIC_MANUAL'"));
    }

    private SqliteConnection FreshV4()
    {
        var connection = SqliteDatabaseFactory.OpenReadWrite(
            Path.Combine(_dir, $"v4-{Guid.NewGuid():N}.db"));

        DatabaseMigrator.Migrate(connection);
        return connection;
    }

    /// <summary>一份"有账可对"的最小数据：一张已结账订单 + 一条明细 + 一条成功流水</summary>
    private static void Seed(SqliteConnection connection)
    {
        Exec(connection, """
            INSERT INTO "order"
                (id, order_no, table_no, people_count, total_cent, paid_cent, status, pay_method, created_at)
            VALUES
                (1, 'Y20261115-0001', '1', 2, 1000, 1000, 'PAID', 'CASH', '2026-11-15 10:00:00');
            """);

        Exec(connection, """
            INSERT INTO order_item
                (id, order_id, dish_id, dish_name, category_id, price_cent, qty, amount_cent, unit, created_at)
            VALUES
                (1, 1, 7, '小炒肉', 1, 500, 2, 1000, '份', '2026-11-15 10:00:00');
            """);

        Exec(connection, """
            INSERT INTO pay_transaction
                (id, order_id, pay_no, method, amount_cent, status, created_at)
            VALUES
                (1, 1, 'P202611150001', 'CASH', 1000, 'SUCCESS', '2026-11-15 10:00:00');
            """);
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Count(SqliteConnection connection, string table) =>
        Convert.ToInt64(
            Scalar(connection, $"SELECT COUNT(*) FROM {table};"),
            System.Globalization.CultureInfo.InvariantCulture);

    private static long Count(SqliteConnection connection, string table, string where) =>
        Convert.ToInt64(
            Scalar(connection, $"SELECT COUNT(*) FROM {table} WHERE {where};"),
            System.Globalization.CultureInfo.InvariantCulture);

    private static long Sum(SqliteConnection connection, string table, string column) =>
        Convert.ToInt64(
            Scalar(connection, $"SELECT IFNULL(SUM({column}), 0) FROM {table};"),
            System.Globalization.CultureInfo.InvariantCulture);

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}

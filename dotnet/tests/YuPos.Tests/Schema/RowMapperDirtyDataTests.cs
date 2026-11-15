using Microsoft.Data.Sqlite;
using YuPos.Data.Diagnostics;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 读库遇到脏数据时的行为（审计 P10.7）。
/// </summary>
/// <remarks>
/// <para>
/// <b>原来会整次读取失败</b>：<c>RowMapper</c> 直接 <c>Convert.ToInt64</c>，
/// 某天有人手工把 <c>qty</c> 写成 <c>'abc'</c>，读订单就抛 <c>FormatException</c>
/// 穿透到全局兜底 → 整页重建 + "刚才有一次操作出错了"，
/// 而真正原因（某一行数据脏了）不会出现在界面上。
/// </para>
/// <para>
/// 现在：能转就转，转不了给默认值并记一条数据告警（自检面板可见）。
/// 反向验证点：把 <c>RowMapper.Convert</c> 改回直接转换，本用例必红。
/// </para>
/// </remarks>
public class RowMapperDirtyDataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rowmap-" + Guid.NewGuid().ToString("N"));

    public RowMapperDirtyDataTests()
    {
        Directory.CreateDirectory(_dir);
        DataWarnings.Clear();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "测试清理：临时目录删不掉不该让测试失败。")]
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        DataWarnings.Clear();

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

    /// <summary>文本型的数字照样读得出来（'2' → 2）。</summary>
    [Fact]
    public void 文本型数字仍能读出正确值()
    {
        using var connection = OpenWithDirtyQuantity("'2'");

        var row = ReadFirst(connection);

        Assert.Equal("小炒肉", row.DishName);
        Assert.Equal(2, row.Qty);
    }

    /// <summary>
    /// 彻底转不了的值按 0 读，**并且记一条数据告警** —— 不能安静地当成 0。
    /// </summary>
    [Fact]
    public void 转不了的值按零读并记告警()
    {
        using var connection = OpenWithDirtyQuantity("'abc'");

        var row = ReadFirst(connection);

        Assert.Equal("小炒肉", row.DishName);
        Assert.Equal(0, row.Qty);

        var warnings = DataWarnings.All;

        Assert.Contains(warnings, w => w.Contains("qty", StringComparison.Ordinal));
    }

    /// <summary>同一条列只记一条告警（一次翻页可能撞上几百行同样的脏数据）。</summary>
    [Fact]
    public void 同一条列的告警只记一次()
    {
        using var connection = OpenWithDirtyQuantity("'abc'");

        // 多读几次，告警不该越堆越多
        ReadFirst(connection);
        ReadFirst(connection);
        ReadFirst(connection);

        Assert.Single(DataWarnings.All, w => w.Contains("qty", StringComparison.Ordinal));
    }

    private static YuPos.Domain.Entities.OrderItem ReadFirst(SqliteConnection connection)
    {
        var repo = new SqliteRepository<YuPos.Domain.Entities.OrderItem>(
            connection,
            "order_item",
            "id");

        return Assert.Single(repo.All());
    }

    private SqliteConnection OpenWithDirtyQuantity(string literal)
    {
        var file = Path.Combine(_dir, $"dirty-{Guid.NewGuid():N}.db");
        var connection = SqliteDatabaseFactory.OpenReadWrite(file);

        DatabaseMigrator.Migrate(connection);

        Exec(connection, """
            INSERT INTO "order" (id, order_no, table_no, total_cent, paid_cent, status, created_at)
            VALUES (1, 'Y20261115-0001', '1', 1000, 0, 'PENDING', '2026-11-15 12:00:00');
            """);

        // qty 是 INTEGER 列，但 SQLite 允许把文本塞进去（不是 STRICT 表），
        // 这正是"有人手工改库"之后的样子
        Exec(connection, $"""
            INSERT INTO order_item
                (id, order_id, dish_id, dish_name, price_cent, qty, amount_cent, unit, created_at)
            VALUES (1, 1, 7, '小炒肉', 500, {literal}, 1000, '份', '2026-11-15 12:00:00');
            """);

        return connection;
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

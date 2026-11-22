using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// v5 迁移：历史订单的让价怎么回填。
/// </summary>
/// <remarks>
/// <b>只有真收过钱的单才可能让过价</b>。待结与作废的 <c>paid_cent</c> 本来就是 0，
/// 直接 <c>total_cent - paid_cent</c> 会把"整单未付"算成"打了全折" ——
/// 那会让月底的让价合计莫名其妙多出一大截。
/// </remarks>
public class DiscountBackfillTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "discfill-" + Guid.NewGuid().ToString("N"));

    public DiscountBackfillTests() => Directory.CreateDirectory(_dir);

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

    [Fact]
    public void 历史让价按已收款单回填_未结与作废记零()
    {
        var file = Path.Combine(_dir, "v4.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);

        // 造一个"停在 v4 的现场库"
        DatabaseMigrator.MigrateTo(connection, 4);

        Exec(connection, """
            INSERT INTO "order" (id, order_no, table_no, total_cent, paid_cent, status, created_at)
            VALUES
                (1, 'Y20261115-0001', '1', 2800, 2500, 'PAID',     '2026-11-15 12:00:00'),
                (2, 'Y20261115-0002', '2', 2800, 0,    'PENDING',  '2026-11-15 12:10:00'),
                (3, 'Y20261115-0003', '3', 2800, 0,    'CANCELLED','2026-11-15 12:20:00');
            """);

        DatabaseMigrator.Migrate(connection);

        Assert.Equal(Migrations.LatestVersion, DatabaseMigrator.GetSchemaVersion(connection));

        // 已收款的单：让价 = 2800 - 2500
        Assert.Equal(300, Scalar(connection, "SELECT discount_cent FROM \"order\" WHERE id = 1;"));

        // 未结与作废：0（不是 2800）
        Assert.Equal(0, Scalar(connection, "SELECT discount_cent FROM \"order\" WHERE id = 2;"));
        Assert.Equal(0, Scalar(connection, "SELECT discount_cent FROM \"order\" WHERE id = 3;"));
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        return Convert.ToInt64(
            command.ExecuteScalar() ?? 0L,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Exec(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

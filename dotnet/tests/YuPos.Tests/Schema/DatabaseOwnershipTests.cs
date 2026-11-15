using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 库文件的"认领"与拒绝（审计 P5.2）。
/// </summary>
/// <remarks>
/// 防的是误用而不是攻击：有人把别的 SQLite 文件放到库路径上（或恢复备份时弄错了文件），
/// 程序会在打开阶段就说清楚，而不是在错结构上读写、报一堆 <c>no such column</c>。
/// </remarks>
public class DatabaseOwnershipTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbowner-" + Guid.NewGuid().ToString("N"));

    public DatabaseOwnershipTests() => Directory.CreateDirectory(_dir);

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

    /// <summary>新建的空库会被写上本程序指纹。</summary>
    [Fact]
    public void 新建的库会被写上指纹()
    {
        var file = Path.Combine(_dir, "fresh.db");

        using (var connection = SqliteDatabaseFactory.OpenReadWrite(file))
        {
            // 只要能打开就说明认领成功
            Assert.NotNull(connection);
        }

        Assert.Equal(SqliteDatabaseFactory.ApplicationId, ReadApplicationId(file));
    }

    /// <summary>
    /// **自己的老库（application_id = 0）要被认领，而不是拒绝**。
    /// </summary>
    /// <remarks>
    /// 现场所有存量库都是加这个标记之前建的（=0）。把它们判成"别人的库"
    /// 就等于把每一家店都挡在门外。
    /// </remarks>
    [Fact]
    public void 老库会被补写指纹而不是拒绝()
    {
        var file = Path.Combine(_dir, "legacy.db");

        CreateForeignDb(file, applicationId: 0);

        using (var connection = SqliteDatabaseFactory.OpenReadWrite(file))
        {
            Assert.NotNull(connection);
        }

        Assert.Equal(SqliteDatabaseFactory.ApplicationId, ReadApplicationId(file));
    }

    /// <summary>别人的 SQLite 库明确拒绝，并说清该怎么办。</summary>
    [Fact]
    public void 别的程序的库被拒绝()
    {
        var file = Path.Combine(_dir, "foreign.db");

        CreateForeignDb(file, applicationId: 0x1234_5678);

        var ex = Assert.Throws<InvalidOperationException>(
            () => SqliteDatabaseFactory.OpenReadWrite(file));

        Assert.Contains("不是 yupos 的数据库", ex.Message, StringComparison.Ordinal);
    }

    private static void CreateForeignDb(string file, int applicationId)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file }.ToString());

        connection.Open();

        Execute(connection, $"PRAGMA application_id = {applicationId};");
        Execute(connection, "CREATE TABLE whoever (id INTEGER PRIMARY KEY);");
    }

    private static int ReadApplicationId(string file)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA application_id;";

        return Convert.ToInt32(command.ExecuteScalar() ?? 0, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

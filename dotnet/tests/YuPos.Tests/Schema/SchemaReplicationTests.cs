using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// P1 的核心验收：**C# 迁移产出的库结构，必须与旧版 Node 迁移逐项一致**。
///
/// <para>这是整个重构里最能防"悄悄跑偏"的一道闸。schema 一旦漂移，
/// 后果是升级后旧数据读不出来、或者新写的行旧版读不了 —— 而这类问题
/// 往往到现场才暴露。所以拿旧版真实迁移结果作为基准，逐列、逐外键、逐索引比对。</para>
///
/// <para>基准文件 <c>fixtures/expected-schema-v6.txt</c> 由
/// <c>scripts/make-db-fixture.mjs</c> 从旧版迁移结果导出并入库（纯结构、无经营数据）。</para>
/// </summary>
public class SchemaReplicationTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(),
        $"yupos-schema-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        // Microsoft.Data.Sqlite 默认启用连接池：连接 Dispose 后只是归还池，
        // 底层文件句柄仍然开着，直接删临时库会报"文件被另一个进程占用"。
        // 池对生产是好事（收银时反复开关连接的开销被摊掉），所以这里清池而不是关掉池。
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
    public async Task CSharp迁移的库结构与旧版逐项一致()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        var result = DatabaseMigrator.Migrate(connection);

        Assert.Equal(Migrations.LatestVersion, result.To);
        Assert.Equal(6, result.Applied.Count); // 空库应依次跑完 6 个迁移

        var actual = FixturePaths.SplitLines(SchemaSnapshot.Capture(connection));
        var expected = FixturePaths.ReadExpectedSchemaLines();

        AssertSnapshotEquals(expected, actual);
    }

    [Fact]
    public async Task 空库迁移后版本号为6()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        var result = DatabaseMigrator.Migrate(connection);

        Assert.Equal(0, result.From);
        Assert.Equal(6, result.To);
        Assert.True(result.Changed);
        Assert.Equal(6, DatabaseMigrator.GetSchemaVersion(connection));
    }

    [Fact]
    public async Task 重复迁移应幂等()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        var second = DatabaseMigrator.Migrate(connection);

        Assert.Equal(6, second.From);
        Assert.Equal(6, second.To);
        Assert.Empty(second.Applied);
    }

    /// <summary>
    /// 现场的库可能是 v3（迁移 004/005/006 还没跑）。C# 版必须能一路升到 v6，
    /// 而不是只支持"从空库建起"。
    /// </summary>
    [Fact]
    public async Task 旧版v3的库能升级到v6()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.MigrateTo(connection, targetVersion: 3);
        Assert.Equal(3, DatabaseMigrator.GetSchemaVersion(connection));

        var result = DatabaseMigrator.Migrate(connection);

        Assert.Equal(3, result.From);
        Assert.Equal(6, result.To);
        Assert.Equal(3, result.Applied.Count); // 只补 4/5/6

        // 升级后结构应与基准完全一致
        var actual = FixturePaths.SplitLines(SchemaSnapshot.Capture(connection));
        AssertSnapshotEquals(FixturePaths.ReadExpectedSchemaLines(), actual);
    }

    /// <summary>
    /// 库比程序新时必须拒绝启动：低版本程序不理解新列，
    /// 继续写会产生难查的失败，比直接报错糟得多。
    /// </summary>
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

    /// <summary>当前版本号已是最新时应是"什么都没做"</summary>
    [Fact]
    public async Task 最新库再迁移为空操作()
    {
        await using var connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(connection);

        var result = DatabaseMigrator.Migrate(connection);

        Assert.False(result.Changed);
        Assert.Empty(result.Applied);
    }

    /// <summary>
    /// 逐行比对并在失败时指出**第一处差异**及其上下文。
    /// 直接 Assert.Equal 整个字符串在多行场景下给的差异不好读。
    /// </summary>
    private static void AssertSnapshotEquals(string[] expected, string[] actual)
    {
        var max = Math.Max(expected.Length, actual.Length);
        for (var i = 0; i < max; i++)
        {
            var e = i < expected.Length ? expected[i] : "(缺失)";
            var a = i < actual.Length ? actual[i] : "(缺失)";

            if (string.Equals(e, a, StringComparison.Ordinal))
            {
                continue;
            }

            var context = new StringBuilder();
            context.AppendLine(CultureInfo.InvariantCulture, $"库结构在第 {i + 1} 行与旧版基准不一致：");
            context.AppendLine(CultureInfo.InvariantCulture, $"  期望: {e}");
            context.AppendLine(CultureInfo.InvariantCulture, $"  实际: {a}");
            context.AppendLine("  上下文（前后各 2 行）：");
            for (var j = Math.Max(0, i - 2); j < Math.Min(max, i + 3); j++)
            {
                var mark = j == i ? ">>" : "  ";
                var line = j < actual.Length ? actual[j] : "(缺失)";
                context.AppendLine(CultureInfo.InvariantCulture, $"  {mark} {line}");
            }

            context.AppendLine();
            context.AppendLine("若这是有意变更（例如新增迁移），请重跑 node scripts/make-db-fixture.mjs 更新基准，");
            context.AppendLine("并同步更新旧版迁移脚本 —— 两边必须始终一致。");

            Assert.Fail(context.ToString());
        }
    }
}

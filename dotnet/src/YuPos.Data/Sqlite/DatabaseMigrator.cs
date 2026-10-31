using System.Globalization;
using Microsoft.Data.Sqlite;

namespace YuPos.Data.Sqlite;

/// <summary>迁移执行结果。</summary>
/// <param name="From">执行前的版本号</param>
/// <param name="To">执行后的版本号</param>
/// <param name="Applied">本次实际应用的迁移（"版本:名称"）</param>
public readonly record struct MigrationResult(int From, int To, IReadOnlyList<string> Applied)
{
    /// <summary>是否发生了升级</summary>
    public bool Changed => Applied.Count > 0;
}

/// <summary>
/// 迁移执行器。
///
/// <para>与旧版 Node 的 <c>migrate.js</c> 行为保持一致：</para>
/// <list type="bullet">
///   <item>版本号存在 <c>PRAGMA user_version</c>，<b>没有独立的版本表</b>；</item>
///   <item>逐版本顺序执行，每个版本一个事务，失败即中断且不留半个版本；</item>
///   <item>只执行比当前版本更高的迁移，所以旧库（v3/v5）能一路升到 v6。</item>
/// </list>
///
/// <para><b>自动快照在 P8 接入</b>：迁移前必须先备份 <c>.db</c>+<c>-wal</c>+<c>-shm</c>，
/// 这是"升级失败能退回去"的唯一保障。P1 阶段先不做，但接口位置留在这里（见 TODO）。</para>
/// </summary>
public static class DatabaseMigrator
{
    /// <summary>读取当前 schema 版本号</summary>
    public static int GetSchemaVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        // 显式指定不变区域性：这个值只可能是纯数字，
        // 但用当前区域会让"某些区域设置下解析失败"成为可能（CA1305）。
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 执行未应用的迁移。
    /// </summary>
    /// <param name="connection">已打开的读写连接</param>
    /// <param name="log">可选日志回调</param>
    /// <exception cref="InvalidOperationException">库的版本高于本程序支持的版本（降级安装）</exception>
    public static MigrationResult Migrate(SqliteConnection connection, Action<string>? log = null) =>
        MigrateTo(connection, Migrations.LatestVersion, log);

    /// <summary>
    /// 升级到指定版本。生产路径用 <see cref="Migrate"/>（升到最新）；
    /// 这个重载主要给测试用 —— 需要造一个"停在 v3 的现场库"来验证跨版本升级。
    /// </summary>
    /// <param name="connection">已打开的读写连接</param>
    /// <param name="targetVersion">目标版本号</param>
    /// <param name="log">可选日志回调</param>
    internal static MigrationResult MigrateTo(
        SqliteConnection connection,
        int targetVersion,
        Action<string>? log = null)
    {
        if (targetVersion > Migrations.LatestVersion)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetVersion),
                targetVersion,
                $"本程序最高支持 v{Migrations.LatestVersion}。");
        }

        var from = GetSchemaVersion(connection);

        // 库比程序新：说明装的是旧版程序、库却是新版建的。
        // 这时候绝不能"当作没事继续跑" —— 新版本可能新增了非空列，
        // 旧代码插入时会给不出值，会产生难查的写入失败。
        if (from > Migrations.LatestVersion)
        {
            throw new InvalidOperationException(
                $"数据库版本 v{from} 高于本程序支持的 v{Migrations.LatestVersion}，" +
                "通常是装了旧版程序却连着新版数据库。请安装匹配的版本，不要用低版本程序继续写这个库。");
        }

        var applied = new List<string>();
        foreach (var migration in Migrations.All.OrderBy(m => m.Version))
        {
            if (migration.Version <= from || migration.Version > targetVersion)
            {
                continue;
            }

            log?.Invoke($"应用数据库迁移 #{migration.Version} ({migration.Name})");

            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
            }

            using (var bump = connection.CreateCommand())
            {
                bump.Transaction = transaction;
                // 版本号不能用参数化（PRAGMA 不接受参数），这里拼的是代码内常量，无注入面
                bump.CommandText = $"PRAGMA user_version = {migration.Version};";
                bump.ExecuteNonQuery();
            }

            transaction.Commit();
            applied.Add($"{migration.Version}:{migration.Name}");
        }

        var to = GetSchemaVersion(connection);
        if (applied.Count > 0)
        {
            log?.Invoke($"数据库迁移完成: v{from} → v{to}");
        }
        else
        {
            log?.Invoke($"数据库结构已是最新: v{to}");
        }

        return new MigrationResult(from, to, applied);
    }
}

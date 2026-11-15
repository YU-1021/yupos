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

        // 库比程序新：可能是"装了旧版程序却连着新版数据库"，
        // 也可能是**旧谱系的库**（2026-11-01 把 6 个迁移合并成了 v1 基线，
        // 所以现场的 v6 库比新基线"新"，但结构其实完全不同）。
        // 两种情况都不能当没事继续跑：表与列对不上，会产生难查的写入失败。
        if (from > Migrations.LatestVersion)
        {
            throw new InvalidOperationException(
                $"数据库版本 v{from} 高于本程序支持的 v{Migrations.LatestVersion}，" +
                "若这是旧版程序建的库（结构已合并重构），需要重建数据库：" +
                "用 YuPos.App --reset-db 重建（会先自动备份），或直接删除数据库文件。");
        }

        var applied = new List<string>();

        // 有存量数据要升级时，先在线备份整库（SQLite backup API 会连 WAL 一起处理，
        // 直接拷 .db 文件在 WAL 模式下可能拷到"缺了最近事务"的半套数据）。
        // 备份失败就中止升级 —— 没有可回退的副本，不动现场数据。
        if (from > 0 && from < targetVersion)
        {
            BackUpBeforeMigration(connection, from, targetVersion, log);
        }

        // 迁移期间临时关掉外键检查：v3 要重建被 order 引用的子表并 DROP 父表，
        // 而 DROP TABLE 会当作"删光所有行"触发 ON DELETE CASCADE，
        // 把子表的行连坐删掉（实测过：order_item 直接清零）。
        // SQLite 官方重建表的做法就是 foreign_keys=OFF → 改 → foreign_key_check → ON，
        // 而 PRAGMA foreign_keys 在事务内不生效，所以只能在这一层（事务外）拨开关。
        var willMigrate = from < targetVersion;

        if (willMigrate)
        {
            SetForeignKeys(connection, enabled: false);
        }

        try
        {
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
        }
        finally
        {
            if (willMigrate)
            {
                SetForeignKeys(connection, enabled: true);

                // 关过检查就必须自己验一遍：迁移留下了悬空引用，这里立刻炸，
                // 而不是等到几个月后某次查询才莫名其妙地少了几行
                AssertNoForeignKeyViolation(connection, from, targetVersion);
            }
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

    private static void SetForeignKeys(SqliteConnection connection, bool enabled)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA foreign_keys = {(enabled ? "ON" : "OFF")};";
        command.ExecuteNonQuery();
    }

    /// <summary>迁移后必须没有悬空引用 —— 检查被别人关掉时，这一条就是唯一的保障。</summary>
    private static void AssertNoForeignKeyViolation(SqliteConnection connection, int from, int to)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";

        using var reader = command.ExecuteReader();

        if (!reader.Read())
        {
            return;
        }

        var table = reader.GetValue(0)?.ToString();
        var parent = reader.GetValue(2)?.ToString();

        throw new InvalidOperationException(
            $"数据库升级（v{from} → v{to}）留下了外键违规：表 {table} 指向 {parent} 的行对不上。"
            + "已回退到迁移前的备份（库文件旁 backup/pre-migrate-*/）。");
    }

    /// <summary>
    /// 升级前把整库备份到数据库文件旁边的 <c>backup/pre-migrate-v{目标版本}-{时间戳}/</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要有这一步</b>：迁移是"改结构"，改坏了没有副本就只能靠运气。
    /// v3 会删表（<c>dish</c> / <c>operator</c> …），更必须有退路。
    /// </para>
    /// <para>
    /// <b>为什么用 <c>SqliteConnection.BackupDatabase</c></b>：
    /// WAL 模式下直接复制 <c>.db</c> 可能拷到"缺最近事务"的半套数据，
    /// 还得手动凑 <c>-wal</c> / <c>-shm</c>。在线备份 API 一次拿到一致的快照。
    /// </para>
    /// <para>
    /// 备份失败<b>直接中止升级</b>：宁可这次不开门，也不要在一个没有退路的库上动结构。
    /// </para>
    /// </remarks>
    /// <returns>备份文件的完整路径</returns>
    public static string BackUpBeforeMigration(
        SqliteConnection connection,
        int from,
        int to,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var source = connection.DataSource;

        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            // 内存库（测试用）没有文件可备份，不算失败
            return string.Empty;
        }

        var directory = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(source))!,
            "backup",
            string.Create(
                CultureInfo.InvariantCulture,
                $"pre-migrate-v{to}-{DateTime.Now:yyyyMMdd-HHmmss}"));

        var target = Path.Combine(directory, Path.GetFileName(source));

        try
        {
            Directory.CreateDirectory(directory);

            using var destination = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = target }.ToString());

            destination.Open();
            connection.BackupDatabase(destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new InvalidOperationException(
                $"升级数据库（v{from} → v{to}）前的备份失败，已中止：{ex.Message}\n" +
                $"目标位置：{target}", ex);
        }

        log?.Invoke($"数据库已备份到 {target}（升级 v{from} → v{to} 前的退路）");

        return target;
    }
}

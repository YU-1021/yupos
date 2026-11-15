using System.IO;
using Microsoft.Data.Sqlite;
using YuPos.App.Diagnostics;

namespace YuPos.App.Tests;

/// <summary>
/// 数据库备份（<see cref="DatabaseBackup"/>）。
/// </summary>
/// <remarks>
/// <para>
/// 这是"数据丢了还能救回来"的唯一保障，所以测的重点是两件事：
/// </para>
/// <list type="number">
///   <item><b>备份是一致快照</b>：开着 WAL 时最近几笔单还在 <c>-wal</c> 里、
///     没合并进主文件。备份必须把它们也带上 —— 而那恰恰是最想要的那部分。
///     早期版本直接 <c>File.Copy</c> 三件套，主库与 WAL 不是同一时刻的状态，
///     库还可能拷到撕裂页：备份看着有，真出事打开是 malformed。</item>
///   <item><b>保留份数与清理</b>：收银机常年不关机，没有上限会写满磁盘。</item>
/// </list>
/// <para>
/// 所以这里造的是**真的 SQLite 库**，不是随便一个文本文件 ——
/// 用假文件测"拷了几份"会把"备份能不能打开"这件真正要紧的事漏掉。
/// </para>
/// </remarks>
public class DatabaseBackupTests
{
    private static string NewRoot()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "测试清理：临时目录删不掉不该让测试失败。")]
    private static void CleanUp(string dir)
    {
        SqliteConnection.ClearAllPools();

        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
    }

    /// <summary>造一个真的开着 WAL 的 SQLite 库，并写入两笔（第二笔只可能还在 WAL 里）</summary>
    private static string RealDb(string root)
    {
        var file = Path.Combine(root, "yupos.db");

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file }.ToString());

        connection.Open();

        Execute(connection, "PRAGMA journal_mode = WAL;");
        Execute(connection, "CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT);");
        Execute(connection, "INSERT INTO t (v) VALUES ('第一笔');");
        Execute(connection, "INSERT INTO t (v) VALUES ('最后一笔');");

        return file;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long CountRows(string file)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM t;";

        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string IntegrityCheck(string file)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly }.ToString());

        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    /// <summary>
    /// **备份必须带上还在 WAL 里、没合并进主文件的最后几笔单**。
    /// </summary>
    [Fact]
    public void 备份包含还在WAL里没合并的数据()
    {
        var root = NewRoot();

        try
        {
            var db = RealDb(root);

            // 前提：确实是 WAL 模式，而且真有一个 -wal 文件
            Assert.True(File.Exists(db + "-wal"), "测试前提：应该存在 -wal 文件");

            var backup = DatabaseBackup.Run(db, root, new DateTime(2026, 11, 1, 15, 0, 0));

            Assert.NotNull(backup);
            Assert.True(File.Exists(backup!), "主文件没备成");

            // 备份能打开、结构没问题
            Assert.Equal("ok", IntegrityCheck(backup!));

            // 两笔都在（第二笔原本只存在于 -wal 里）
            Assert.Equal(2, CountRows(backup!));

            // 源库没被备份动作改坏
            Assert.Equal(2, CountRows(db));
        }
        finally
        {
            CleanUp(root);
        }
    }

    [Fact]
    public void 库文件不存在时不备份也不抛异常()
    {
        var root = NewRoot();

        try
        {
            var ex = Record.Exception(() =>
            {
                var backup = DatabaseBackup.Run(Path.Combine(root, "没有这个库.db"), root, DateTime.Now);
                Assert.Null(backup);
            });

            Assert.Null(ex);
        }
        finally
        {
            CleanUp(root);
        }
    }

    [Fact]
    public void 同一天只备一次()
    {
        var root = NewRoot();

        try
        {
            var db = RealDb(root);
            var morning = new DateTime(2026, 11, 1, 9, 0, 0);

            Assert.True(DatabaseBackup.NeedsBackup(root, morning), "第一次该备");

            DatabaseBackup.Run(db, root, morning);

            Assert.False(
                DatabaseBackup.NeedsBackup(root, new DateTime(2026, 11, 1, 20, 0, 0)),
                "同一天再开机不该重复备 —— 否则一天开几次机就把 7 份配额占满了");

            Assert.True(
                DatabaseBackup.NeedsBackup(root, new DateTime(2026, 11, 2, 9, 0, 0)),
                "第二天该备");
        }
        finally
        {
            CleanUp(root);
        }
    }

    [Fact]
    public void 只保留最近七份()
    {
        var root = NewRoot();

        try
        {
            var db = RealDb(root);

            // 造 9 天的备份
            for (var day = 1; day <= 9; day++)
            {
                DatabaseBackup.Run(db, root, new DateTime(2026, 11, day, 10, 0, 0));
            }

            var copies = DatabaseBackup.List(root);

            Assert.Equal(DatabaseBackup.KeepCopies, copies.Count);

            // 最新的留着
            Assert.Contains(
                copies,
                c => Path.GetFileName(c.File).Contains("20261109", StringComparison.Ordinal));

            // 最早几天被清掉
            var folder = DatabaseBackup.FolderFor(root);
            Assert.False(
                File.Exists(Path.Combine(folder, "yupos-20261101-100000.db")),
                "超出保留份数的备份没被清掉");

            // 留下来的每一份都得是**能打开**的库（不是拷了一半的残件）
            foreach (var copy in copies)
            {
                Assert.Equal("ok", IntegrityCheck(copy.File));
            }
        }
        finally
        {
            CleanUp(root);
        }
    }

    [Fact]
    public void 没有备份时列表为空而不是抛异常()
    {
        var root = NewRoot();

        try
        {
            Assert.Empty(DatabaseBackup.List(root));
        }
        finally
        {
            CleanUp(root);
        }
    }
}

using System.IO;
using YuPos.App.Diagnostics;

namespace YuPos.App.Tests;

/// <summary>
/// 数据库备份（<see cref="DatabaseBackup"/>）。
/// </summary>
/// <remarks>
/// 这是"数据丢了还能救回来"的唯一保障，所以测的重点是两件事：
/// <list type="number">
///   <item><b>三件套一起备</b>：SQLite 开着 WAL 时最近几笔单还在 <c>-wal</c> 里，
///     只备主文件等于丢单 —— 那恰恰是最想要的那部分。</item>
///   <item><b>保留份数与清理</b>：收银机常年不关机，没有上限会写满磁盘；
///     而清理时必须三件套一起删，只删一部分会留下一堆没法用的残件。</item>
/// </list>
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

    /// <summary>造一个"像真库"的文件（不需要真是 SQLite，备份只管拷文件）</summary>
    private static string FakeDb(string root, string content = "data")
    {
        var file = Path.Combine(root, "yupos.db");
        File.WriteAllText(file, content);
        return file;
    }

    [Fact]
    public void 备份会连wal与shm一起拷()
    {
        var root = NewRoot();

        try
        {
            var db = FakeDb(root, "主库");
            File.WriteAllText(db + "-wal", "还在 WAL 里的最后几笔单");
            File.WriteAllText(db + "-shm", "共享内存索引");

            var backup = DatabaseBackup.Run(db, root, new DateTime(2026, 11, 1, 15, 0, 0));

            Assert.NotNull(backup);
            Assert.True(File.Exists(backup!), "主文件没备成");
            Assert.True(File.Exists(backup + "-wal"), "**-wal 没备**：会把最后几笔单丢掉");
            Assert.True(File.Exists(backup + "-shm"), "-shm 没备");

            Assert.Equal("还在 WAL 里的最后几笔单", File.ReadAllText(backup + "-wal"));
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
            var db = FakeDb(root);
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
    public void 只保留最近七份且三件套一起删()
    {
        var root = NewRoot();

        try
        {
            var db = FakeDb(root);
            File.WriteAllText(db + "-wal", "wal");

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

            // 最早几天被清掉，而且 **-wal 也一起清掉**
            var folder = DatabaseBackup.FolderFor(root);
            Assert.False(
                File.Exists(Path.Combine(folder, "yupos-20261101-100000.db")),
                "超出保留份数的备份没被清掉");
            Assert.False(
                File.Exists(Path.Combine(folder, "yupos-20261101-100000.db-wal")),
                "**只删主文件、留下 -wal**：会攒下一堆没法用的残件");

            // 每一份都得是完整的三件套（这里主库有 wal，就该有对应的 wal 文件）
            foreach (var copy in copies)
            {
                Assert.True(File.Exists(copy.File + "-wal"), $"{Path.GetFileName(copy.File)} 缺 -wal");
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

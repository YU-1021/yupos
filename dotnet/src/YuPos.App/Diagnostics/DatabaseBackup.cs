// 整个文件刻意"吞掉"所有异常：备份的第一职责是"自己绝不成为故障源"。
// 硬盘满、文件被占用、权限不足 —— 任何一种都不该让收银起不来。
// 失败只记日志（自检面板上会显示"还没有备份"），收银照常。
#pragma warning disable CA1031 // Do not catch general exception types

using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace YuPos.App.Diagnostics;

/// <summary>
/// 数据库备份：每天一份，保留最近若干份。
///
/// <para><b>为什么要自动做</b>：手工备份的现实是"想起来才做" ——
/// 而硬盘坏、系统重装、误删数据库都发生在没备份的那一天。
/// 收银数据是这家店的账，丢了没法重建。</para>
///
/// <para><b>一致性快照，不是拷文件</b>：
/// 走 SQLite 的在线备份 API（<c>BackupDatabase</c>），拿到的是同一时刻的一致状态，
/// 并且自动包含还在 <c>-wal</c> 里、尚未合并进主文件的最后几笔单。
/// 早期版本直接 <c>File.Copy</c> 三件套 —— 主库与 WAL 不同时刻、主库可能撕裂、
/// <c>-shm</c> 还会让恢复方按错误索引回放，结果是"备份看着有、真出事打不开"。</para>
///
/// <para>
/// 位置：<c>{输出目录}\backup\yupos-20261101-021530.db</c>，
/// 与日志、模拟打印、数据库快照放在同一个诊断目录，出问题只让人找一个地方。
/// </para>
///
/// <para>
/// <b>失败不能让程序起不来</b>：备份不成功只记日志，继续收银 ——
/// 打不开收银是立刻的损失，没备份是概率风险。
/// </para>
/// </summary>
public static class DatabaseBackup
{
    /// <summary>保留最近几份</summary>
    public const int KeepCopies = 7;

    private const string FolderName = "backup";

    /// <summary>
    /// 今天该不该备份（同一天只备一次）。
    /// </summary>
    /// <remarks>
    /// 判断依据是<b>文件名里的日期</b>而不是"上次备份时间"：
    /// 收银机可能一天开关好几次，每次启动都备一份会很快塞满 <see cref="KeepCopies"/> 份，
    /// 于是真正需要的"上周三那份"被挤掉了。
    /// </remarks>
    public static bool NeedsBackup(string outputDir, DateTime now)
    {
        try
        {
            var folder = FolderFor(outputDir);
            if (!Directory.Exists(folder))
            {
                return true;
            }

            var prefix = $"yupos-{now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-";

            return Directory.GetFiles(folder, $"{prefix}*.db").Length == 0;
        }
        catch
        {
            // 判断不出来就按"该备"处理：宁可多重备一份，也不要漏
            return true;
        }
    }

    /// <summary>
    /// 备份一次，并清理超出保留份数的旧备份。
    /// </summary>
    /// <param name="databaseFile">当前数据库文件</param>
    /// <param name="outputDir">输出目录（默认「桌面\yupos-诊断」）</param>
    /// <param name="now">当前时间（测试注入用）</param>
    /// <returns>备份文件路径；没做或失败时为 null</returns>
    public static string? Run(string databaseFile, string outputDir, DateTime now)
    {
        try
        {
            if (!File.Exists(databaseFile))
            {
                return null;
            }

            var folder = FolderFor(outputDir);
            Directory.CreateDirectory(folder);

            var stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var target = Path.Combine(folder, $"yupos-{stamp}.db");

            // **用 SQLite 的在线备份，不用 File.Copy**
            // 活库直接拷三件套会出事：主库在 T1 拷、-wal 在 T2 拷，
            // 两者不是同一时刻的状态；主库自身也可能拷到撕裂页；-shm 只是共享内存索引，
            // 单独拷过去还会让恢复方按错误的 WAL 索引回放。
            // 结果就是"备份看起来有，真出事打开是 malformed" ——
            // 而这是这家店唯一的账目副本。
            CopySnapshot(databaseFile, target);

            if (!IsHealthy(target))
            {
                TryDelete(target);
                AppLog.Warn($"备份校验没通过，已丢弃这份备份：{Path.GetFileName(target)}");
                return null;
            }

            Purge(folder, KeepCopies);
            AppLog.Info($"已备份数据库到 {target}");

            return target;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "备份数据库");
            return null;
        }
    }

    /// <summary>
    /// 用 SQLite 在线备份 API 做一个**一致快照**。
    /// </summary>
    /// <remarks>
    /// 只读打开源库再 <c>BackupDatabase</c>：SQLite 会在页级加锁，
    /// 拿到的是同一时刻的一致状态，且自动包含还在 WAL 里、尚未合并进主文件的最后几笔单。
    /// 收银进程同时写着也没关系 —— 这正是它比 <c>File.Copy</c> 强的地方。
    /// </remarks>
    private static void CopySnapshot(string databaseFile, string target)
    {
        var sourceInfo = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadOnly
        };

        var targetInfo = new SqliteConnectionStringBuilder { DataSource = target };

        using var source = new SqliteConnection(sourceInfo.ToString());
        source.Open();

        using var destination = new SqliteConnection(targetInfo.ToString());
        destination.Open();

        source.BackupDatabase(destination);
    }

    /// <summary>备份文件能不能用：<c>PRAGMA integrity_check</c> 必须返回 ok</summary>
    private static bool IsHealthy(string file)
    {
        try
        {
            var info = new SqliteConnectionStringBuilder
            {
                DataSource = file,
                Mode = SqliteOpenMode.ReadOnly
            };

            using var connection = new SqliteConnection(info.ToString());
            connection.Open();

            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";

            return string.Equals(command.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "校验备份文件");
            return false;
        }
    }

    /// <summary>备份目录</summary>
    public static string FolderFor(string outputDir) =>
        Path.Combine(Hardware.Printing.OutputPaths.Resolve(outputDir), FolderName);

    /// <summary>
    /// 现有备份（新的在前）。
    /// </summary>
    /// <remarks>自检面板用它显示"最近备份是什么时候、有几份"。</remarks>
    public static IReadOnlyList<(string File, DateTime Time)> List(string outputDir)
    {
        try
        {
            var folder = FolderFor(outputDir);
            if (!Directory.Exists(folder))
            {
                return [];
            }

            return
            [
                .. Directory.GetFiles(folder, "yupos-*.db")
                    .Select(f => (File: f, Time: File.GetLastWriteTime(f)))
                    .OrderByDescending(x => x.Time)
            ];
        }
        catch
        {
            return [];
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            DeleteIfExists(file);
        }
        catch
        {
            // 删不掉就算了：留一份坏备份不影响收银，下次 Purge 会处理
        }
    }

    /// <summary>
    /// 只留最近 <paramref name="keep"/> 份。
    /// </summary>
    /// <remarks>
    /// 按<b>主文件</b>分组判断：每份备份的主文件、<c>-wal</c>、<c>-shm</c>
    /// 必须同生同死，只删其中一部分会留下一堆没法用的残件。
    /// </remarks>
    private static void Purge(string folder, int keep)
    {
        try
        {
            var sets = Directory.GetFiles(folder, "yupos-*.db")
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
                .ToArray();

            foreach (var old in sets.Skip(keep))
            {
                File.Delete(old);
                DeleteIfExists(old + "-wal");
                DeleteIfExists(old + "-shm");
                AppLog.Info($"清理过期备份 {Path.GetFileName(old)}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "清理过期备份");
        }
    }

    private static void DeleteIfExists(string file)
    {
        if (File.Exists(file))
        {
            File.Delete(file);
        }
    }
}

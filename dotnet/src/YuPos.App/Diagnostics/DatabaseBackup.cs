// 整个文件刻意"吞掉"所有异常：备份的第一职责是"自己绝不成为故障源"。
// 硬盘满、文件被占用、权限不足 —— 任何一种都不该让收银起不来。
// 失败只记日志（自检面板上会显示"还没有备份"），收银照常。
#pragma warning disable CA1031 // Do not catch general exception types

using System.Globalization;
using System.IO;

namespace YuPos.App.Diagnostics;

/// <summary>
/// 数据库备份：每天一份，保留最近若干份。
///
/// <para><b>为什么要自动做</b>：手工备份的现实是"想起来才做" ——
/// 而硬盘坏、系统重装、误删数据库都发生在没备份的那一天。
/// 收银数据是这家店的账，丢了没法重建。</para>
///
/// <para><b>三件套一起备</b>（<c>db</c> + <c>-wal</c> + <c>-shm</c>）：
/// SQLite 开着 WAL 时，最近的改动可能在 <c>-wal</c> 里而<b>不在主库文件里</b>。
/// 只备主文件会丢掉最后几笔单 —— 而那恰恰是你最想要的。
/// 旧版就是这么备的，这里保持一致。</para>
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

            // 三件套一起备：只备主文件会丢掉还在 -wal 里的最后几笔单
            CopyIfExists(databaseFile, target);
            CopyIfExists(databaseFile + "-wal", target + "-wal");
            CopyIfExists(databaseFile + "-shm", target + "-shm");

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

    private static void CopyIfExists(string source, string target)
    {
        if (File.Exists(source))
        {
            File.Copy(source, target, overwrite: true);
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

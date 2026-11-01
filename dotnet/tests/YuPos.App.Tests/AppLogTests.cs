using System.IO;
using YuPos.App.Diagnostics;

namespace YuPos.App.Tests;

/// <summary>
/// 运行日志（<see cref="AppLog"/>）。
/// </summary>
/// <remarks>
/// 这个组件的价值全在"出问题时还在"。所以测试重点不是"能写进去"，
/// 而是<b>坏情况下也不能反过来把程序搞坏</b>：不抛异常、不写爆磁盘、多线程不串。
/// </remarks>
public class AppLogTests
{
    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logt-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void 初始化后能写入并读出()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);
            AppLog.Info("一条普通记录");
            AppLog.Warn("一条警告");

            Assert.NotNull(AppLog.CurrentFile);
            Assert.StartsWith(dir, AppLog.CurrentFile!, StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(AppLog.CurrentFile!);

            Assert.Contains("一条普通记录", text, StringComparison.Ordinal);
            Assert.Contains("[WARN]", text, StringComparison.Ordinal);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Fact]
    public void 异常会连同类型消息与堆栈一起记下()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);

            try
            {
                throw new InvalidOperationException("外层原因", new FormatException("真正的根因"));
            }
            // 这里就是要抓一个任意异常喂给日志组件，所以 catch (Exception) 是刻意的
            catch (InvalidOperationException ex)
            {
                AppLog.Error(ex, "点菜页刷新购物车");
            }

            var text = File.ReadAllText(AppLog.CurrentFile!);

            Assert.Contains("点菜页刷新购物车", text, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
            Assert.Contains("外层原因", text, StringComparison.Ordinal);

            // **内层异常必须也写出来**：真正的原因常常在里面那层
            Assert.Contains("FormatException", text, StringComparison.Ordinal);
            Assert.Contains("真正的根因", text, StringComparison.Ordinal);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Fact]
    public void 最近报错能读回来且只给错误()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);

            // Init 自己会写一条 INFO，它不该出现在"最近报错"里
            AppLog.Info("这只是一条信息");

            AppLog.Error(new InvalidOperationException("第一次崩"));
            AppLog.Error(new InvalidOperationException("第二次崩"));

            var errors = AppLog.RecentErrors();

            Assert.Equal(2, errors.Count);
            Assert.Contains(errors, e => e.Contains("第二次崩", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("第一次崩", StringComparison.Ordinal));
            Assert.DoesNotContain(errors, e => e.Contains("这只是一条信息", StringComparison.Ordinal));
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Fact]
    public void 还没初始化时写日志不抛异常()
    {
        // 不能要求"必须先 Init"—— 崩溃可能发生在装配阶段，那时日志还没挂上。
        // 这种时候写日志应当是静默无效，绝不能自己抛出来。
        var ex = Record.Exception(() =>
        {
            AppLog.Info("还没初始化");
            AppLog.Warn("还没初始化");
            AppLog.Error(new InvalidOperationException("还没初始化"));
        });

        Assert.Null(ex);
    }

    /// <summary>
    /// 目录不可用时（比如被当成了一个文件）也**不能抛**。
    /// </summary>
    [Fact]
    public void 目录不可用时不抛异常()
    {
        var dir = NewDir();
        var blocker = Path.Combine(dir, "blocked");

        try
        {
            // 用一个同名文件把目录位置占掉，逼日志目录建不出来
            File.WriteAllText(blocker, "我不是目录");

            var ex = Record.Exception(() =>
            {
                AppLog.Init(blocker);
                AppLog.Info("写不进去也不该抛");
            });

            Assert.Null(ex);
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Fact]
    public void 多线程同时写不会串行()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);

            // 界面线程、打印线程、将来的支付轮询都会写；串行会导致半行日志
            Parallel.For(0, 200, i => AppLog.Info($"并发 {i}"));

            var text = File.ReadAllText(AppLog.CurrentFile!);

            for (var i = 0; i < 200; i++)
            {
                Assert.Contains($"并发 {i}", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            CleanUp(dir);
        }
    }

    [Fact]
    public void 超过保留期的旧日志会被清掉()
    {
        var dir = NewDir();

        try
        {
            var logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);

            var old = Path.Combine(logs, "yupos-20200101.log");
            File.WriteAllText(old, "很久以前");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-(AppLog.KeepDays + 5)));

            var recent = Path.Combine(logs, "yupos-20261101.log");
            File.WriteAllText(recent, "最近");
            File.SetLastWriteTime(recent, DateTime.Now.AddDays(-1));

            AppLog.Init(dir);

            Assert.False(File.Exists(old), "超过保留期的日志应当被清掉");
            Assert.True(File.Exists(recent), "保留期内的日志不能删");
        }
        finally
        {
            CleanUp(dir);
        }
    }
}

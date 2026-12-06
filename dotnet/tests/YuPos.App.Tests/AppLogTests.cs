using System.IO;
using YuPos.App.Diagnostics;

namespace YuPos.App.Tests;

/// <summary>
/// 运行日志（<see cref="AppLog"/>）。
/// </summary>
/// <remarks>
/// 这个组件的价值全在"出问题时还在"。所以测试重点不是"能写进去"，
/// 而是<b>坏情况下也不能反过来把程序搞坏</b>：不抛异常、不写爆磁盘、多线程不串。
/// <para>
/// 另一组断言针对目录结构本身：<b>按日期分文件夹</b>、
/// <b>完整日志与错误日志各一个文件</b>。这两条是"事后能不能找到东西"的前提，
/// 结构一变，人照着旧说明是翻不到的。
/// </para>
/// </remarks>
public class AppLogTests
{
    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "logt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>今天的日期文件夹（日志实际写在这里面）</summary>
    private static string TodayDir()
    {
        var day = AppLog.TodayDirectory;
        Assert.False(string.IsNullOrEmpty(day), "Init 之后应当能算出今天的日期文件夹");
        return day;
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

    /// <summary>
    /// 日志落在 <c>logs\yyyy-MM-dd\</c> 这样的日期文件夹里 —— 每天一个新文件夹。
    /// </summary>
    [Fact]
    public void 日志按日期分文件夹存放()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);
            AppLog.Info("记一条");

            Assert.NotNull(AppLog.CurrentFile);

            var day = TodayDir();

            // logs\2026-12-05\yupos.log
            Assert.Equal(
                Path.Combine(dir, "logs"),
                AppLog.Directory,
                ignoreCase: true);
            Assert.Equal(
                Path.Combine(dir, "logs", DateTime.Now.ToString(AppLog.DayFolderFormat, System.Globalization.CultureInfo.InvariantCulture)),
                day,
                ignoreCase: true);
            Assert.Equal(Path.Combine(day, AppLog.FullFileName), AppLog.CurrentFile, ignoreCase: true);
            Assert.True(File.Exists(AppLog.CurrentFile), "完整日志应当已经落盘");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    /// <summary>
    /// <b>错误单独一个文件</b>：同一行同时进完整日志与错误日志，
    /// 而 INFO/WARN 只在完整日志里 —— 否则"错误日志"又变成一个需要筛的大文件。
    /// </summary>
    [Fact]
    public void 错误日志单独成文件且只含错误()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir);
            AppLog.Info("这只是一条信息");

            // 还没出过错：错误文件不该存在（Init 自己写的是 INFO）
            Assert.Null(AppLog.CurrentErrorFile);

            AppLog.Error(new InvalidOperationException("崩了一次"), "结算页");

            Assert.NotNull(AppLog.CurrentErrorFile);
            Assert.Equal(
                Path.Combine(TodayDir(), AppLog.ErrorFileName),
                AppLog.CurrentErrorFile,
                ignoreCase: true);

            var error = File.ReadAllText(AppLog.CurrentErrorFile!);
            var full = File.ReadAllText(AppLog.CurrentFile!);

            // 错误文件里有这条错误
            Assert.Contains("崩了一次", error, StringComparison.Ordinal);
            Assert.Contains("[ERROR]", error, StringComparison.Ordinal);

            // 错误文件里没有普通流水
            Assert.DoesNotContain("这只是一条信息", error, StringComparison.Ordinal);
            Assert.DoesNotContain("[INFO]", error, StringComparison.Ordinal);

            // 完整日志里两样都在
            Assert.Contains("这只是一条信息", full, StringComparison.Ordinal);
            Assert.Contains("崩了一次", full, StringComparison.Ordinal);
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
            // 这里就是要抓一个任意异常喂给日志组件，所以 catch 是刻意的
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

            // 错误日志里同样要有完整的一份（店主只会发这一个文件出来）
            var error = File.ReadAllText(AppLog.CurrentErrorFile!);
            Assert.Contains("真正的根因", error, StringComparison.Ordinal);
            Assert.Contains("堆栈：", error, StringComparison.Ordinal);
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

    /// <summary>
    /// 设置里单独指了日志目录时，就写在那个目录下（不再套一层输出目录）。
    /// </summary>
    [Fact]
    public void 可以指定日志目录()
    {
        var dir = NewDir();

        try
        {
            var output = Path.Combine(dir, "out");
            var logs = Path.Combine(dir, "别处", "logs");

            AppLog.Init(output, logs);
            AppLog.Info("写到指定的地方");

            Assert.Equal(logs, AppLog.Directory, ignoreCase: true);
            Assert.StartsWith(logs, AppLog.CurrentFile!, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(AppLog.CurrentFile));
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
    public void 超过保留期的日期文件夹会被清掉()
    {
        var dir = NewDir();
        const int Keep = 30;

        try
        {
            var logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);

            var oldDay = Path.Combine(
                logs,
                DateTime.Now.AddDays(-(Keep + 5)).ToString(
                    AppLog.DayFolderFormat,
                    System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(oldDay);
            File.WriteAllText(Path.Combine(oldDay, AppLog.FullFileName), "很久以前");

            var recentDay = Path.Combine(
                logs,
                DateTime.Now.AddDays(-1).ToString(
                    AppLog.DayFolderFormat,
                    System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(recentDay);
            File.WriteAllText(Path.Combine(recentDay, AppLog.FullFileName), "最近");

            AppLog.Init(dir, logDir: null, keepDays: Keep);

            Assert.False(Directory.Exists(oldDay), "超过保留期的日期文件夹应当被整个删掉");
            Assert.True(Directory.Exists(recentDay), "保留期内的不能删");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    /// <summary>
    /// 名字不是日期的目录/文件<b>不许动</b>：店主可能自己也往这里放东西。
    /// </summary>
    [Fact]
    public void 认不出日期的目录不会被删()
    {
        var dir = NewDir();

        try
        {
            var logs = Path.Combine(dir, "logs");
            var mine = Path.Combine(logs, "我自己放的");
            Directory.CreateDirectory(mine);

            var mineFile = Path.Combine(mine, "说明.txt");
            File.WriteAllText(mineFile, "别删我");

            // 把时间改老：如果按"最后写入时间"一刀切，它就会被误删
            Directory.SetLastWriteTime(mine, DateTime.Now.AddDays(-1000));
            File.SetLastWriteTime(mineFile, DateTime.Now.AddDays(-1000));

            // 显式给保留天数：不给就是"永不过期"，那这个用例什么也证明不了
            AppLog.Init(dir, logDir: null, keepDays: 30);

            Assert.True(File.Exists(mineFile), "名字不是日期的目录不该被清理");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    /// <summary>
    /// 升级上来的机器根目录里还躺着旧版平铺的 <c>yupos-YYYYMMDD.log</c>：
    /// 过期的要清掉，否则那份旧日志会永远留着。
    /// </summary>
    [Fact]
    public void 旧版平铺的过期日志会被清掉()
    {
        var dir = NewDir();

        try
        {
            var logs = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logs);

            var old = Path.Combine(logs, "yupos-20200101.log");
            File.WriteAllText(old, "很久以前");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-35));

            // 文件名里的日期必须落在保留期内，
            // 否则这条断言会随真实日期变红（2026-11-01 在今天已经算过期了）
            var recent = Path.Combine(
                logs,
                "yupos-" + DateTime.Now.AddDays(-1).ToString(
                    "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture) + ".log");
            File.WriteAllText(recent, "最近");
            File.SetLastWriteTime(recent, DateTime.Now.AddDays(-1));

            AppLog.Init(dir, logDir: null, keepDays: 30);

            Assert.False(File.Exists(old), "超过保留期的旧日志应当被清掉");
            Assert.True(File.Exists(recent), "保留期内的不能删");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    /// <summary>
    /// <b>默认永不过期</b>：不填天数就一条都不删。
    /// </summary>
    /// <remarks>
    /// 这是刻意选的默认值：日志是"这单到底收没收钱"的证据，
    /// 自动删掉的风险比占那几十兆磁盘大得多。想删得自己填天数。
    /// </remarks>
    [Fact]
    public void 默认永不过期不删任何日志()
    {
        var dir = NewDir();

        try
        {
            var logs = Path.Combine(dir, "logs");

            var oldDay = Path.Combine(
                logs,
                DateTime.Now.AddDays(-1000).ToString(
                    AppLog.DayFolderFormat,
                    System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(oldDay);

            var oldFile = Path.Combine(oldDay, AppLog.FullFileName);
            File.WriteAllText(oldFile, "三年前的日志");

            // 旧版平铺格式同理：默认也不清
            var oldFlat = Path.Combine(logs, "yupos-20200101.log");
            File.WriteAllText(oldFlat, "旧版平铺");

            AppLog.Init(dir);

            Assert.Equal(0, AppLog.KeepDays);
            Assert.True(File.Exists(oldFile), "默认不删日期文件夹");
            Assert.True(File.Exists(oldFlat), "默认也不清旧格式文件");
        }
        finally
        {
            CleanUp(dir);
        }
    }

    /// <summary>保留天数是设置项：传进来要生效、要能读回，改回 0 就恢复"永不删"</summary>
    [Fact]
    public void 保留天数可以指定也能读回()
    {
        var dir = NewDir();

        try
        {
            AppLog.Init(dir, logDir: null, keepDays: 7);
            Assert.Equal(7, AppLog.KeepDays);

            AppLog.Init(dir);
            Assert.Equal(0, AppLog.KeepDays);
        }
        finally
        {
            CleanUp(dir);
        }
    }
}

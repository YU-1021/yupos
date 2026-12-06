// 整个文件刻意"吞掉"所有异常：日志组件的第一职责是"自己绝不成为故障源"。
// 它常在崩溃处理里被调用 —— 自己再抛一次，就把"能查的问题"变成"查不了的问题"。
// 所以这里统一关掉 CA1031，而不是在六个地方各写一遍同样的 SuppressMessage。
#pragma warning disable CA1031 // Do not catch general exception types

using System.Globalization;
using System.IO;
using System.Text;
using YuPos.Hardware.Printing;

namespace YuPos.App.Diagnostics;

/// <summary>
/// 程序日志：按日期分文件夹，每天两个文件 —— 完整日志与错误日志各一份。
///
/// <para><b>目录结构</b></para>
/// <code>
/// {日志根目录}\
///   2026-12-05\
///     yupos.log        完整日志（INFO / WARN / ERROR 全有，按时间顺序）
///     yupos-error.log  错误日志（只有 ERROR，含异常类型、消息、内层、堆栈）
///   2026-12-04\
///     ...
/// </code>
///
/// <para>
/// 日志根目录默认是 <c>{输出目录}\logs</c>（输出目录默认「桌面\yupos-诊断」），
/// 可以在「设置 → 店铺与运行 → 日志目录」里改到别处。
/// </para>
///
/// <para><b>为什么分成两个文件</b>：出事时店主只需把 <c>yupos-error.log</c> 发出来，
/// 完整日志里的几百条开单/打印流水不用跟着走。两个文件在同一目录，
/// 要追一条错误的前后发生了什么，打开旁边的 <c>yupos.log</c> 就能看到。</para>
///
/// <para><b>三条硬规矩</b>（都是踩过的教训）：</para>
/// <list type="number">
///   <item><b>写日志本身绝不能抛异常</b>：它常在崩溃处理里被调用，
///     自己再抛一次就把"能查的问题"变成"查不了的问题"。全部包在 try 里。</item>
///   <item><b>上限与保留策略必须有</b>：收银机一天几百单、常年不关机，
///     没有上限的日志迟早把磁盘写满 —— 满盘的后果比丢日志严重得多。</item>
///   <item><b>多线程安全</b>：界面线程、打印线程、将来的支付轮询都会写。</item>
/// </list>
/// </summary>
public static class AppLog
{
    /// <summary>单个日志文件的上限（超过就另起一个）</summary>
    public const long MaxFileBytes = 20L * 1024 * 1024;

    /// <summary>
    /// 默认保留天数：<b>0 = 永不过期</b>。
    /// </summary>
    /// <remarks>
    /// 默认不删是刻意的：店里那台机器一天写不了几兆，一年也就一两百兆，
    /// 真出纠纷（"这单到底收没收钱"）时去年的日志就是证据。
    /// 怕占地方的人可以在「设置 → 日志保留天数」里填一个数。
    /// </remarks>
    public const int KeepDaysDefault = 0;

    /// <summary>当前生效的保留天数（0 = 永不过期）</summary>
    public static int KeepDays => _keepDays;

    private static int _keepDays = KeepDaysDefault;

    /// <summary>完整日志的文件名</summary>
    public const string FullFileName = "yupos.log";

    /// <summary>错误日志的文件名（只含 ERROR 记录）</summary>
    public const string ErrorFileName = "yupos-error.log";

    /// <summary>日期文件夹的命名格式</summary>
    /// <remarks>
    /// 用 <c>yyyy-MM-dd</c> 而不是 <c>yyyyMMdd</c>：在资源管理器里按名称排序时
    /// 两种都能排对，但"2026-12-05"人眼一眼就能读出日期，翻日志时不必数位。
    /// </remarks>
    public const string DayFolderFormat = "yyyy-MM-dd";

    private static readonly object Gate = new();

    private static string? _root;
    private static bool _ready;

    /// <summary>日志根目录（未初始化时为 null）。日期文件夹在它下面</summary>
    public static string? Directory => _root;

    /// <summary>今天的日期文件夹（未初始化时为 null）</summary>
    public static string? TodayDirectory =>
        _root is null ? null : DayDirectoryFor(_root, DateTime.Now);

    /// <summary>当前正在写的完整日志（还没写过时为 null）</summary>
    public static string? CurrentFile { get; private set; }

    /// <summary>当前正在写的错误日志（今天还没出过错时为 null）</summary>
    public static string? CurrentErrorFile { get; private set; }

    /// <summary>
    /// 初始化。
    /// </summary>
    /// <param name="outputDir">输出目录；留空则用默认的「桌面\yupos-诊断」</param>
    /// <param name="logDir">
    /// 日志根目录（设置里那一项）。留空则用 <c>{输出目录}\logs</c>。
    /// </param>
    /// <param name="keepDays">
    /// 保留天数，<b>0 = 永不过期</b>（默认）。超过这个天数的日期文件夹会在初始化时被删掉。
    /// </param>
    /// <remarks>
    /// 可以在启动早期调用；<b>重复调用是安全的</b>（换目录时会重新清理旧文件）。
    /// 启动时会调两次：先默认目录（保证崩溃时也有日志），装配完按配置再指一次。
    /// </remarks>
    public static void Init(string? outputDir = null, string? logDir = null, int keepDays = KeepDaysDefault)
    {
        lock (Gate)
        {
            try
            {
                var resolved = ResolveRoot(outputDir, logDir);

                // 目录没变就不重复记一行：程序启动会调两次，
                // 两次都一样时那条重复记录只会让人以为"启动了两次"
                var changed = !string.Equals(_root, resolved, StringComparison.OrdinalIgnoreCase)
                    || _keepDays != Math.Max(0, keepDays);

                _root = resolved;
                _keepDays = Math.Max(0, keepDays);

                // 换了目录就把"当前文件"清掉：否则界面会指着上一个目录里的文件
                // （测试里这一点很直观：同进程换目录后 CurrentFile 还是新建之前那个）
                if (changed)
                {
                    CurrentFile = null;
                    CurrentErrorFile = null;
                }

                // **先关掉再建目录**：建不出来（磁盘满/无权限/同名文件占位）时
                // 必须停在"不能写"，而不是让后续写入每次都去试探
                _ready = false;
                System.IO.Directory.CreateDirectory(_root);
                _ready = true;

                PurgeOldFiles();

                if (changed)
                {
                    Write("INFO", $"日志目录 {_root}（保留：{RetentionText()}）");
                }
            }
            catch
            {
                // 建不出日志目录不该让程序起不来；后续写日志会静默跳过
                _ready = false;
            }
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    /// <summary>记一次异常（完整日志与错误日志各写一份）</summary>
    /// <param name="ex">异常</param>
    /// <param name="context">出事的场景，例如"点菜页刷新购物车"</param>
    public static void Error(Exception ex, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(ex);

        var header = string.IsNullOrWhiteSpace(context) ? "未处理异常" : $"未处理异常（{context}）";

        // 内部异常一并写出来：真正的根因常常在里面那层
        var detail = new StringBuilder();
        detail.Append(header).Append('：').AppendLine(ex.GetType().FullName ?? ex.GetType().Name);
        detail.Append("消息：").AppendLine(ex.Message);

        var inner = ex.InnerException;
        var depth = 1;
        while (inner is not null && depth <= 5)
        {
            detail.Append("── 内层 ").Append(depth).Append('：')
                .AppendLine(inner.GetType().FullName ?? inner.GetType().Name);
            detail.Append("   ").AppendLine(inner.Message);
            inner = inner.InnerException;
            depth++;
        }

        detail.Append("堆栈：").Append(ex.StackTrace);

        Write("ERROR", detail.ToString());
    }

    /// <summary>
    /// 读最近几条 ERROR（自检面板用）。
    /// </summary>
    /// <remarks>
    /// 读<b>今天的错误日志</b>：收银员要的是"刚才那次崩是什么原因"。
    /// 以前是在完整日志里按级别筛，现在错误本来就是独立文件，直接读它即可 ——
    /// 文件小一个数量级，翻几十兆历史的事也不用担心。
    /// </remarks>
    public static IReadOnlyList<string> RecentErrors(int maxLines = 8)
    {
        lock (Gate)
        {
            try
            {
                var file = CurrentErrorFile;

                if (file is null && _root is not null)
                {
                    // 今天还没出过错、但上次启动留下的错误日志里可能已经有记录
                    file = Path.Combine(DayDirectoryFor(_root, DateTime.Now), ErrorFileName);
                }

                if (file is null || !File.Exists(file))
                {
                    return [];
                }

                var lines = File.ReadAllLines(file, Encoding.UTF8);
                var errors = new List<string>();

                // 倒着找 ERROR 块。注意**不能按行首判断** ——
                // 每行开头是时间戳（"2026-11-01 14:06:41.123 [ERROR] ..."），
                // 只认开头会一条都找不到（这个坑是被测试逮出来的）。
                for (var i = lines.Length - 1; i >= 0 && errors.Count < maxLines; i--)
                {
                    if (!IsRecord(lines[i], "[ERROR]"))
                    {
                        continue;
                    }

                    // 只取这一行（异常类型）与"消息："那一行，够定位了；
                    // 堆栈等细节留在文件里，需要时打开日志看
                    var block = new List<string> { lines[i] };

                    for (var j = i + 1; j < lines.Length && j <= i + 5; j++)
                    {
                        if (IsRecord(lines[j], "[INFO]") ||
                            IsRecord(lines[j], "[WARN]") ||
                            IsRecord(lines[j], "[ERROR]"))
                        {
                            break;
                        }

                        if (lines[j].StartsWith("消息：", StringComparison.Ordinal))
                        {
                            block.Add(lines[j]);
                            break;
                        }
                    }

                    errors.Insert(0, string.Join("　", block));
                }

                return errors;
            }
            catch
            {
                return [];
            }
        }
    }

    /// <summary>
    /// 解析日志根目录。
    /// </summary>
    /// <param name="outputDir">统一输出目录（配置里的 <c>app.outputDir</c>）</param>
    /// <param name="logDir">日志目录（配置里的 <c>app.logDir</c>）；留空则用输出目录下的 logs</param>
    /// <remarks>
    /// <b>为什么默认在输出目录下而不是 %APPDATA%</b>：出了事要让人一眼找到文件。
    /// 收银机上 %APPDATA% 是隐藏目录，桌面才是"打开就能看见"的地方；
    /// 而且备份、模拟小票本来就都在那一个文件夹里。
    /// 想放别处（比如 D 盘或共享盘）就在设置里改 <c>app.logDir</c>。
    /// </remarks>
    public static string ResolveRoot(string? outputDir = null, string? logDir = null) =>
        string.IsNullOrWhiteSpace(logDir)
            ? Path.Combine(OutputPaths.Resolve(outputDir), "logs")
            : Path.GetFullPath(logDir.Trim());

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>这一行是不是某条记录的开头（级别标记在行中间，因为行首是时间戳）</summary>
    private static bool IsRecord(string line, string levelTag) =>
        line.Contains(levelTag, StringComparison.Ordinal);

    private static string DayDirectoryFor(string root, DateTime time) =>
        Path.Combine(root, time.ToString(DayFolderFormat, CultureInfo.InvariantCulture));

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (!_ready || _root is null)
            {
                return;
            }

            try
            {
                var now = DateTime.Now;
                var dayDir = DayDirectoryFor(_root, now);

                // 跨零点时这里就会落到新一天的文件夹 —— 不用等到重启
                System.IO.Directory.CreateDirectory(dayDir);

                var line = $"{now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} "
                    + $"[{level}] [线程 {Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";

                Append(Path.Combine(dayDir, FullFileName), line);
                CurrentFile = Path.Combine(dayDir, FullFileName);

                // **错误另存一份**：只写 ERROR。INFO/WARN 不进错误日志，
                // 否则"错误日志"迟早又变成一个需要筛的大文件。
                if (level == "ERROR")
                {
                    var errorFile = Path.Combine(dayDir, ErrorFileName);
                    Append(errorFile, line);
                    CurrentErrorFile = errorFile;
                }
            }
            catch
            {
                // 见类注释第 1 条：写日志失败绝不外抛
            }
        }
    }

    /// <summary>追加一行（顺带处理单文件上限）</summary>
    private static void Append(string file, string line)
    {
        RollIfTooBig(file);
        File.AppendAllText(file, line, Encoding.UTF8);
    }

    /// <summary>
    /// 当前文件超过上限就把它挪到 <c>.1</c>（覆盖上一次的 .1）并另起。
    /// </summary>
    /// <remarks>
    /// 只留一份 .1 而不是无限编号：一个 20MB 的"上一个文件"够追溯了，
    /// 编号无限会变成另一种形式的"日志把磁盘写满"。
    /// </remarks>
    private static void RollIfTooBig(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length < MaxFileBytes)
            {
                return;
            }

            var rolled = file + ".1";
            File.Delete(rolled);
            File.Move(file, rolled);
        }
        catch
        {
            // 滚动失败就继续往原文件写：宁可文件变大，也不要丢日志
        }
    }

    /// <summary>保留策略的人话描述（写进启动日志，省得事后猜"日志为什么没删/怎么少了"）</summary>
    private static string RetentionText() =>
        _keepDays <= 0 ? "永不过期" : $"最近 {_keepDays} 天";

    /// <summary>
    /// 删掉超过保留期的日志（<b>保留天数为 0 时什么都不删</b>）。
    /// </summary>
    /// <remarks>
    /// <b>按日期文件夹整体删</b>：一天两个文件，按天算反而比按文件算更不容易漏。
    /// 另外顺带清理升级前平铺在根目录的 <c>yupos-YYYYMMDD.log</c>，
    /// 否则老机器上那份旧日志会永远留着。
    /// <para>
    /// 名字不是日期格式的目录/文件<b>一律不动</b> —— 用户可能自己也往这里放过东西。
    /// </para>
    /// </remarks>
    private static void PurgeOldFiles()
    {
        if (_root is null)
        {
            return;
        }

        // 0 = 永不过期：连遍历都不做。店里那台机器一天几兆，
        // 留着的价值（"这单到底收没收钱"）比省下那点磁盘大得多。
        if (_keepDays <= 0)
        {
            return;
        }

        var deadline = DateTime.Now.Date.AddDays(-_keepDays);

        try
        {
            foreach (var dir in System.IO.Directory.GetDirectories(_root))
            {
                if (!DateTime.TryParseExact(
                        Path.GetFileName(dir),
                        DayFolderFormat,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var day))
                {
                    continue;
                }

                if (day.Date >= deadline)
                {
                    continue;
                }

                try
                {
                    System.IO.Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // 某个文件正被记事本打开就删不掉：跳过这一个，不影响其它
                }
            }
        }
        catch
        {
            // 根目录列不出来就算了，不影响使用
        }

        try
        {
            foreach (var file in System.IO.Directory.GetFiles(_root, "yupos-*.log*"))
            {
                // 新结构里的日期文件夹内的文件由上面那段管，这里只管根目录的平铺旧文件
                if (DateTime.TryParseExact(
                        Path.GetFileNameWithoutExtension(file),
                        "'yupos-'yyyyMMdd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var day) && day.Date < deadline)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // 同上：单个删不掉不影响其它
                    }

                    continue;
                }

                // 认不出日期的（含 .log.1 这类滚动文件）按最后写入时间判断
                try
                {
                    if (File.GetLastWriteTime(file) < deadline)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // 同上
                }
            }
        }
        catch
        {
            // 同上
        }
    }
}

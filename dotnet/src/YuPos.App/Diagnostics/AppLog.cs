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
/// 程序日志：按天写文件，单文件到 20MB 就另起，只留最近 30 天。
///
/// <para><b>三条硬规矩</b>（都是踩过的教训）：</para>
/// <list type="number">
///   <item><b>写日志本身绝不能抛异常</b>：它常在崩溃处理里被调用，
///     自己再抛一次就把"能查的问题"变成"查不了的问题"。全部包在 try 里。</item>
///   <item><b>上限与保留策略必须有</b>：收银机一天几百单、常年不关机，
///     没有上限的日志迟早把磁盘写满 —— 满盘的后果比丢日志严重得多。</item>
///   <item><b>多线程安全</b>：界面线程、打印线程、将来的支付轮询都会写。</item>
/// </list>
///
/// <para>
/// 位置：<c>{输出目录}\logs\yupos-yyyy-MM-dd.log</c>
/// （输出目录默认是「桌面\yupos-诊断」，与模拟打印、数据库备份放在一起，
/// 出问题只让人找一个地方）。
/// </para>
/// </summary>
public static class AppLog
{
    /// <summary>单个日志文件的上限（超过就另起一个）</summary>
    public const long MaxFileBytes = 20L * 1024 * 1024;

    /// <summary>日志保留天数</summary>
    public const int KeepDays = 30;

    private static readonly object Gate = new();

    private static string? _directory;
    private static bool _ready;

    /// <summary>日志目录（未初始化时为 null）</summary>
    public static string? Directory => _directory;

    /// <summary>当前正在写的文件（未初始化或还没写过时为 null）</summary>
    public static string? CurrentFile { get; private set; }

    /// <summary>
    /// 初始化。
    /// </summary>
    /// <param name="outputDir">输出目录；留空则用默认的「桌面\yupos-诊断」</param>
    /// <remarks>可以在启动早期调用；<b>重复调用是安全的</b>（换目录时会重新清理旧文件）。</remarks>
    public static void Init(string? outputDir = null)
    {
        lock (Gate)
        {
            try
            {
                var resolved = Path.Combine(OutputPaths.Resolve(outputDir), "logs");

                // 目录没变就不重复记一行：程序启动会调两次（先默认目录、装配后按配置再指一次），
                // 两次都一样时那条重复记录只会让人以为"启动了两次"
                var changed = !string.Equals(_directory, resolved, StringComparison.OrdinalIgnoreCase);

                _directory = resolved;
                System.IO.Directory.CreateDirectory(_directory);
                _ready = true;

                PurgeOldFiles();

                if (changed)
                {
                    Write("INFO", $"日志目录 {_directory}");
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

    /// <summary>记一次异常（含类型、消息、堆栈）</summary>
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
    /// 只读<b>当天</b>那个文件：收银员要的是"刚才那次崩是什么原因"，
    /// 翻几十兆的历史文件既慢又没必要。
    /// </remarks>
    public static IReadOnlyList<string> RecentErrors(int maxLines = 8)
    {
        lock (Gate)
        {
            try
            {
                var file = CurrentFile ?? FilePathFor(DateTime.Now);

                if (!File.Exists(file))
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

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>这一行是不是某条记录的开头（级别标记在行中间，因为行首是时间戳）</summary>
    private static bool IsRecord(string line, string levelTag) =>
        line.Contains(levelTag, StringComparison.Ordinal);

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (!_ready || _directory is null)
            {
                return;
            }

            try
            {
                var now = DateTime.Now;
                var file = FilePathFor(now);

                RollIfTooBig(file);

                var line = $"{now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} "
                    + $"[{level}] [线程 {Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}";

                File.AppendAllText(file, line, Encoding.UTF8);
                CurrentFile = file;
            }
            catch
            {
                // 见类注释第 1 条：写日志失败绝不外抛
            }
        }
    }

    private static string FilePathFor(DateTime time) =>
        Path.Combine(
            _directory ?? System.IO.Directory.GetCurrentDirectory(),
            $"yupos-{time.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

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

    /// <summary>删掉超过保留期的日志</summary>
    private static void PurgeOldFiles()
    {
        try
        {
            if (_directory is null)
            {
                return;
            }

            var deadline = DateTime.Now.AddDays(-KeepDays);

            foreach (var file in System.IO.Directory.GetFiles(_directory, "yupos-*.log*"))
            {
                if (File.GetLastWriteTime(file) < deadline)
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // 删不掉就算了，不影响使用
        }
    }
}

using System.Globalization;
using System.Text;

namespace YuPos.Hardware.Printing;

/// <summary>模拟打印的输入。</summary>
/// <param name="Kind">单据类型（receipt / kitchen / slip-order / slip-add / test）</param>
/// <param name="Label">附加标签（补打、加菜单等），可空</param>
/// <param name="PrinterName">目标打印机名；未配置时传空</param>
/// <param name="Content">**实际要送到打印机的内容**（文本版，人类可读）</param>
/// <param name="Buffer">ESC/POS 字节；为空则只写文本</param>
/// <param name="PaperCols">纸宽列数</param>
/// <param name="SimulateDir">模拟目录；为空则用统一输出目录</param>
public sealed record SimulatedPrintRequest(
    string Kind,
    string? Label,
    string? PrinterName,
    string Content,
    byte[]? Buffer,
    int? PaperCols = null,
    string? SimulateDir = null);

/// <summary>
/// 模拟打印：把"本该送到打印机的内容"写成本地文件。
///
/// <para>
/// 用途有两个，都很实际：
/// </para>
/// <list type="number">
///   <item><b>没有打印机时也能验证排版</b>：开发机、办公室都不一定有热敏机，
///     但店主想先看看小票长什么样；</item>
///   <item><b>出问题时留证据</b>：实机上打歪了、乱码了，把 txt 与 bin 发给技术，
///     比在电话里描述"那个字好像是方的"有效得多。</item>
/// </list>
///
/// <para>
/// txt 里同时给出三段：抬头信息、实际内容、ESC/POS 指令清单。
/// 指令清单是关键 —— 排版问题在纸上看不出来，要看字节。
/// </para>
/// </summary>
public static class SimulatedPrintWriter
{
    /// <summary>写出模拟打印文件，返回结果</summary>
    public static PrintResult Write(SimulatedPrintRequest request, string? printTime = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var dir = OutputPaths.Resolve(request.SimulateDir, ensure: true);

        // 时间戳只到秒。出厨房单时几道菜是连着投递的，同一秒内完全可能投两次；
        // 若两份的标签又相同（比如"同一样菜"的首菜单与加菜单），
        // 文件名就会撞上 —— 后写的把先写的**覆盖**掉，诊断目录里只见得到最后一张。
        // 所以标签里带上单据类型（first / add），撞名时再加序号兜底。
        var stamp = (printTime ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace(" ", "-", StringComparison.Ordinal);

        var label = string.IsNullOrWhiteSpace(request.Label)
            ? string.Empty
            : $"-{OutputPaths.SafeFileName(request.Label)}";

        var baseName = $"{stamp}-{OutputPaths.SafeFileName(request.Kind)}{label}";
        baseName = MakeUnique(dir, baseName);

        var printerName = string.IsNullOrWhiteSpace(request.PrinterName) ? "(未配置)" : request.PrinterName;
        var notConfigured = printerName == "(未配置)";

        var header = string.Join(
            '\n',
            "════════════════ yupos 模拟打印 ════════════════",
            $"打印时间 : {printTime ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
            $"单据类型 : {request.Kind}{(string.IsNullOrWhiteSpace(request.Label) ? string.Empty : $" / {request.Label}")}",
            $"目标打印机: {printerName}{(notConfigured ? "（未配置真实打印机，仅模拟）" : string.Empty)}",
            $"纸张列数 : {request.PaperCols?.ToString(CultureInfo.InvariantCulture) ?? "-"}",
            $"字节数   : {request.Buffer?.Length.ToString(CultureInfo.InvariantCulture) ?? "-"}",
            "────────────────────────────────────────────────",
            $"以下为实际要送到打印机的内容（{(request.Buffer is { Length: > 0 } ? "按 GB18030 解码" : "文本")}）：",
            string.Empty);

        var body = $"{header}{request.Content}\n";

        var tail = string.Empty;
        if (request.Buffer is { Length: > 0 })
        {
            var trace = EscPosTrace.Describe(request.Buffer);
            tail = string.Join(
                '\n',
                string.Empty,
                "────────────────────────────────────────────────",
                $"ESC/POS 指令清单（原始 {request.Buffer.Length} 字节）：",
                string.Join('\n', trace),
                string.Empty,
                $"另外已写出原始字节文件：{baseName}.bin",
                "若中文乱码，请检查打印机编码设置（本系统默认 GB18030）。");
        }

        var txtPath = Path.Combine(dir, $"{baseName}.txt");
        File.WriteAllText(txtPath, body + tail, new UTF8Encoding(false));

        string? binPath = null;
        if (request.Buffer is { Length: > 0 })
        {
            binPath = Path.Combine(dir, $"{baseName}.bin");
            File.WriteAllBytes(binPath, request.Buffer);
        }

        var bytes = request.Buffer?.Length ?? Encoding.UTF8.GetByteCount(request.Content);

        // 模拟模式下"送达"就是把文件写出来了 —— 这一点比真机还确定，
        // 所以给的是 Confirmed（真机的 Confirmed 要求作业真的离开队列）
        return new PrintResult(
            Delivery: PrintDelivery.Confirmed,
            Simulated: true,
            Message: $"模拟打印已写出：{txtPath}",
            FilePath: txtPath,
            BinaryPath: binPath,
            CostMs: 0);
    }

    /// <summary>
    /// 让文件名唯一：撞名时加 <c>-2</c>、<c>-3</c> 这样的序号。
    /// </summary>
    /// <remarks>
    /// <b>宁可有重复文件，也不能丢</b>：诊断目录的用途就是"当时到底打了什么"，
    /// 一旦覆盖就再也查不出少的那张纸是哪个菜。
    /// </remarks>
    private static string MakeUnique(string dir, string baseName)
    {
        if (!File.Exists(Path.Combine(dir, $"{baseName}.txt")))
        {
            return baseName;
        }

        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName}-{i.ToString(CultureInfo.InvariantCulture)}";

            if (!File.Exists(Path.Combine(dir, $"{candidate}.txt")))
            {
                return candidate;
            }
        }

        // 理论上到不了这里；真到了也别覆盖，用 tick 兜底
        return $"{baseName}-{DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture)}";
    }
}
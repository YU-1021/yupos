using YuPos.Domain.Runtime;

namespace YuPos.Hardware.Printing;

/// <summary>
/// 打印投递：按运行模式决定送真机还是写模拟文件。
///
/// <para>
/// 把"用什么模式"的判断收在一处：模式是生产就走 RAW，是模拟就写文件。
/// 如果让每个调用点自己判断，迟早会出现"以为在模拟、结果打了真单"（或者反过来）。
/// </para>
/// </summary>
public sealed class PrintDispatcher
{
    private readonly Func<ModeEffects> _effects;
    private readonly string? _simulateDir;
    private readonly Func<PrintVerifyOptions> _verify;

    /// <param name="effects">当前运行模式的派生开关</param>
    /// <param name="simulateDir">模拟目录；为空则用统一输出目录</param>
    /// <param name="verify">送达确认的开关与等待上限；为空则默认"确认、2 秒"</param>
    public PrintDispatcher(
        Func<ModeEffects> effects,
        string? simulateDir = null,
        Func<PrintVerifyOptions>? verify = null)
    {
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
        _simulateDir = simulateDir;
        _verify = verify ?? (() => PrintVerifyOptions.Default);
    }

    /// <summary>当前是否模拟模式</summary>
    public bool IsSimulating => _effects().PrinterSimulate;

    /// <summary>模拟目录（模拟模式下文件写到哪）</summary>
    public string SimulateDir => OutputPaths.Resolve(_simulateDir);

    /// <summary>
    /// 投递一份打印内容。
    /// </summary>
    /// <param name="printerName">目标打印机名</param>
    /// <param name="buffer">ESC/POS 字节</param>
    /// <param name="content">文本版内容（RAW 失败时供系统打印兜底；模拟模式下写进 txt）</param>
    /// <param name="kind">单据类型（用于文件名与日志）</param>
    /// <param name="label">附加标签，可空</param>
    /// <param name="paperCols">纸宽列数</param>
    /// <param name="verify">本次投递的确认参数；为空则用装配时的默认策略</param>
    public PrintResult Dispatch(
        string? printerName,
        byte[] buffer,
        string content,
        string kind,
        string? label = null,
        int? paperCols = null,
        PrintVerifyOptions? verify = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        if (IsSimulating)
        {
            return SimulatedPrintWriter.Write(
                new SimulatedPrintRequest(kind, label, printerName, content, buffer, paperCols, _simulateDir));
        }

        if (string.IsNullOrWhiteSpace(printerName))
        {
            // 没有配置打印机：不回退到"随便找一台"，而是明确告诉调用方去走系统打印兜底。
            // 静默打到默认打印机（可能是 PDF 或办公室激光机）会让收银员莫名其妙。
            return new PrintResult(
                PrintDelivery.Failed,
                Simulated: false,
                Message: "未配置打印机，请改用系统打印或到「打印机设置」里指定");
        }

        return RawPrinter.Send(
            printerName,
            buffer,
            $"{kind}{(string.IsNullOrWhiteSpace(label) ? string.Empty : $" {label}")}",
            verify ?? _verify());
    }

    /// <summary>发送开钱箱指令（走小票机的 ESC/POS 脉冲）</summary>
    public PrintResult OpenCashDrawer(string? printerName, int pin = 0)
    {
        if (IsSimulating)
        {
            return new PrintResult(PrintDelivery.Confirmed, true, "模拟模式：钱箱指令未真实发送");
        }

        if (string.IsNullOrWhiteSpace(printerName))
        {
            return new PrintResult(PrintDelivery.Failed, false, "未配置打印机，无法弹钱箱");
        }

        var builder = new EscPosBuilder();
        builder.OpenDrawer(pin);

        // 钱箱脉冲不是"文档"，没有作业可查；所以关掉送达确认，
        // 结论只能是"指令已发出"，弹没弹开要看人和钱箱
        var sent = RawPrinter.Send(printerName, builder.Build(), "开钱箱", PrintVerifyOptions.Off);

        return sent.Failed
            ? sent
            : sent with { Message = "已发送开钱箱指令（钱箱是否弹开无法确认）" };
    }
}

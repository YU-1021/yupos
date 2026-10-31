using System.Runtime.InteropServices;

namespace YuPos.Hardware.Printing;

/// <summary>投递结果。</summary>
/// <param name="Printed">是否确实送到了目标（或写成了模拟文件）</param>
/// <param name="Simulated">是否走的是模拟通道</param>
/// <param name="Message">可展示给收银员的说明</param>
/// <param name="FilePath">模拟模式下写出的 txt 路径</param>
/// <param name="BinaryPath">模拟模式下写出的 bin 路径</param>
/// <param name="CostMs">耗时（毫秒）</param>
public readonly record struct PrintResult(
    bool Printed,
    bool Simulated,
    string Message,
    string? FilePath = null,
    string? BinaryPath = null,
    long CostMs = 0);

/// <summary>
/// RAW 直连打印机（Windows）。
///
/// <para>
/// 原理：<c>winspool.drv</c> 的 <c>OpenPrinter / StartDocPrinter / WritePrinter</c>
/// 把 ESC/POS 字节直接交给打印后台，<b>不经过驱动渲染</b>。
/// 这是唯一能保证小票排版不被驱动"重新排版"的方式（驱动会把每个字符当图形处理，
/// 导致切纸指令失效、条码变成乱码）。
/// </para>
///
/// <para>
/// <b>为什么要重写这一层</b>：旧版用 PowerShell 内联 C# 调同一套 API，
/// 每次打印都要起一个 PowerShell 进程并现场编译 C#（实测空启动 736ms + 编译 1295ms），
/// 一张小票要 1.5~2 秒。改成进程内 P/Invoke 后是毫秒级。
/// </para>
///
/// <para>
/// 不需要任何厂商 SDK 或驱动 DLL，Win7 SP1+ 都自带 <c>winspool.drv</c>。
/// </para>
/// </summary>
public static class RawPrinter
{
    private const int DocumentInfoSize = 20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string DocumentName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? OutputFile;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string DataType;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenPrinter(string printerName, out IntPtr handle, IntPtr defaults);

    [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClosePrinter(IntPtr handle);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int StartDocPrinter(IntPtr handle, int level, ref DocInfo docInfo);

    [DllImport("winspool.drv", EntryPoint = "EndDocPrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDocPrinter(IntPtr handle);

    [DllImport("winspool.drv", EntryPoint = "StartPagePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", EntryPoint = "EndPagePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", EntryPoint = "WritePrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WritePrinter(IntPtr handle, IntPtr bytes, int count, out int written);

    [DllImport("winspool.drv", EntryPoint = "AbortPrinter", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AbortPrinter(IntPtr handle);

    /// <summary>当前平台是否支持 RAW 直连</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>
    /// 把字节流直接投递到指定打印机。
    /// </summary>
    /// <param name="printerName">Windows 打印机名</param>
    /// <param name="buffer">ESC/POS 字节</param>
    /// <param name="documentName">打印任务名（会显示在打印队列里）</param>
    /// <exception cref="InvalidOperationException">打开打印机失败（多半是名字不对或脱机）</exception>
    public static PrintResult Send(string printerName, byte[] buffer, string documentName = "yupos 小票")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(buffer);

        if (buffer.Length == 0)
        {
            throw new InvalidOperationException("打印内容为空");
        }

        if (!IsSupported)
        {
            throw new InvalidOperationException("RAW 打印当前仅支持 Windows");
        }

        var started = Environment.TickCount64;
        var handle = IntPtr.Zero;
        var documentStarted = false;
        var pageStarted = false;

        try
        {
            if (!OpenPrinter(printerName, out handle, IntPtr.Zero))
            {
                throw new InvalidOperationException(
                    $"打开打印机「{printerName}」失败：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
            }

            var docInfo = new DocInfo
            {
                DocumentName = documentName,
                OutputFile = null,
                DataType = "RAW"
            };

            if (StartDocPrinter(handle, 1, ref docInfo) == 0)
            {
                throw new InvalidOperationException(
                    $"提交打印任务失败：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
            }

            documentStarted = true;

            if (!StartPagePrinter(handle))
            {
                throw new InvalidOperationException(
                    $"开始打印页失败：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
            }

            pageStarted = true;

            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                if (!WritePrinter(handle, pinned.AddrOfPinnedObject(), buffer.Length, out var written) ||
                    written != buffer.Length)
                {
                    throw new InvalidOperationException(
                        $"写入打印机失败（已写 {written}/{buffer.Length} 字节）：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
                }
            }
            finally
            {
                pinned.Free();
            }

            EndPagePrinter(handle);
            pageStarted = false;
            EndDocPrinter(handle);
            documentStarted = false;

            var cost = Environment.TickCount64 - started;
            return new PrintResult(true, false, $"已投递 {buffer.Length} 字节到「{printerName}」", CostMs: cost);
        }
        finally
        {
            if (pageStarted)
            {
                EndPagePrinter(handle);
            }

            if (documentStarted)
            {
                // 中途失败要中止任务，否则打印队列里会留一个永远不完成的作业
                AbortPrinter(handle);
            }

            if (handle != IntPtr.Zero)
            {
                ClosePrinter(handle);
            }
        }
    }

    /// <summary>把 Win32 错误码转成人能读的说明（只翻译最常见的几个）</summary>
    private static string DescribeWin32Error(int code) => code switch
    {
        0 => "无错误",
        2 => "找不到打印机（打印机名拼错或未安装）",
        5 => "拒绝访问（打印后台权限不足）",
        1801 => "打印机名无效",
        1808 => "打印机脱机或未就绪",
        1722 => "RPC 服务器不可用（打印后台服务未启动）",
        1726 => "RPC 连接失败",
        _ => $"Win32 错误 {code}"
    };
}

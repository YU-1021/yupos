using System.Runtime.InteropServices;

namespace YuPos.Hardware.Printing;

/// <summary>
/// 一张纸的送达结论。
/// </summary>
/// <remarks>
/// <b>为什么不用 bool</b>：<c>WritePrinter</c> 成功只代表<b>打印后台收下了字节</b>。
/// 打印机没开机、纸抽光、勾了"脱机使用"时后台照样收单、把作业挂在队列里 ——
/// 这时说"已打印"就是把"没打出来"说成"打出来了"，厨房那张纸永远不会有。
/// 所以要有"已确认"和"已提交但没确认"两档。
/// </remarks>
public enum PrintDelivery
{
    /// <summary>有证据：作业已离开队列且期间没有错误位（<b>唯一能说"打出来了"的一档</b>）</summary>
    Confirmed,

    /// <summary>已交给打印后台，但没能确认纸出来了（要人看一眼）</summary>
    Spooled,

    /// <summary>明确没打出来（没投递 / 队列报错）</summary>
    Failed
}

/// <summary>送达确认的开关与等待上限。</summary>
/// <param name="Enabled">是否去打印后台确认（关掉就只能报"已提交"）</param>
/// <param name="TimeoutMs">最多等多久</param>
public readonly record struct PrintVerifyOptions(bool Enabled, int TimeoutMs)
{
    public static PrintVerifyOptions Default => new(true, 2000);

    public static PrintVerifyOptions Off => new(false, 0);
}

/// <summary>投递结果。</summary>
/// <param name="Delivery">送达结论，见 <see cref="PrintDelivery"/></param>
/// <param name="Simulated">是否走的是模拟通道</param>
/// <param name="Message">可展示给收银员的说明</param>
/// <param name="FilePath">模拟模式下写出的 txt 路径</param>
/// <param name="BinaryPath">模拟模式下写出的 bin 路径</param>
/// <param name="CostMs">耗时（毫秒）</param>
/// <param name="JobId">
/// 打印后台的作业号（<b>事后复核靠它</b>）。
/// 没有作业号就没法回答"过一会儿纸出来了没"，只能一直显示失败。
/// </param>
/// <param name="PrinterName">投给的打印机名（复核时要按名字重新打开）</param>
public readonly record struct PrintResult(
    PrintDelivery Delivery,
    bool Simulated,
    string Message,
    string? FilePath = null,
    string? BinaryPath = null,
    long CostMs = 0,
    uint? JobId = null,
    string? PrinterName = null)
{
    /// <summary>是否**已确认**出纸（只有这一档算成功）</summary>
    public bool Confirmed => Delivery == PrintDelivery.Confirmed;

    /// <summary>是否明确失败</summary>
    public bool Failed => Delivery == PrintDelivery.Failed;
}

/// <summary>
/// 一次"事后复核"的原始观测结果（判定在 <see cref="SpoolJobProbe.Recheck"/>）。
/// </summary>
/// <param name="Completed">作业已不在队列且查询没出错</param>
/// <param name="StillQueued">作业还在队列里</param>
/// <param name="Status">作业状态位</param>
/// <param name="LookupFailed">这次查询本身失败了</param>
/// <param name="LastError">失败时的 Win32 错误码</param>
public readonly record struct SpoolRecheck(
    bool Completed,
    bool StillQueued,
    uint Status,
    bool LookupFailed,
    int LastError)
{
    /// <summary>本机不支持复核（非 Windows / 没作业号）：按"查不动"处理，绝不当作成功</summary>
    public static SpoolRecheck NotSupported => new(false, false, 0, true, 0);
}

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
/// <b>送达确认（2026-11-15 加）</b>：<c>WritePrinter</c> 成功 ≠ 纸出来了。
/// 所以分三步：<b>① 投递前预检</b>打印机状态（缺纸/脱机/盖子没关就别投，
/// 免得队列里堆一串永远不打的作业）；<b>② 拿到作业号</b>（原来
/// <c>StartDocPrinter</c> 的返回值被丢掉了）；<b>③ 投递后轮询作业状态</b>，
/// 作业离开队列才算确认。判定规则在 <see cref="SpoolJobProbe"/> 里，是纯函数。
/// </para>
///
/// <para>
/// 不需要任何厂商 SDK 或驱动 DLL，Win7 SP1+ 都自带 <c>winspool.drv</c>。
/// </para>
/// </summary>
public static class RawPrinter
{
    /// <summary>轮询作业状态的间隔</summary>
    private const int PollIntervalMs = 100;

    /// <summary>SetJob 的"删除作业"命令</summary>
    private const int JobControlDelete = 2;

    /// <summary>ERROR_INVALID_PARAMETER：作业已不在队列里</summary>
    private const int ErrorInvalidParameter = 87;

    /// <summary>ERROR_INVALID_JOB：同上（部分驱动/后台版本用这个码）</summary>
    private const int ErrorInvalidJob = 1784;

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

    /// <summary>PRINTER_INFO_2（字段顺序必须与 winspool.h 完全一致）</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo2
    {
        public IntPtr ServerName;
        public IntPtr PrinterName;
        public IntPtr ShareName;
        public IntPtr PortName;
        public IntPtr DriverName;
        public IntPtr Comment;
        public IntPtr Location;
        public IntPtr DevMode;
        public IntPtr SepFile;
        public IntPtr PrintProcessor;
        public IntPtr Datatype;
        public IntPtr Parameters;
        public IntPtr SecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint JobCount;
        public uint AveragePpm;
    }

    /// <summary>JOB_INFO_1（同上）</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JobInfo1
    {
        public uint JobId;
        public IntPtr PrinterName;
        public IntPtr MachineName;
        public IntPtr UserName;
        public IntPtr Document;
        public IntPtr Datatype;
        public IntPtr StatusText;
        public uint Status;
        public uint Priority;
        public uint Position;
        public uint TotalPages;
        public uint PagesPrinted;
        public ushort SubmittedYear;
        public ushort SubmittedMonth;
        public ushort SubmittedDayOfWeek;
        public ushort SubmittedDay;
        public ushort SubmittedHour;
        public ushort SubmittedMinute;
        public ushort SubmittedSecond;
        public ushort SubmittedMilliseconds;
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

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPrinter(IntPtr handle, int level, IntPtr buffer, int size, out int needed);

    [DllImport("winspool.drv", EntryPoint = "GetJobW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetJob(IntPtr handle, uint jobId, int level, IntPtr buffer, int size, out int needed);

    [DllImport("winspool.drv", EntryPoint = "SetJobW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetJob(IntPtr handle, uint jobId, int level, IntPtr jobInfo, int command);

    /// <summary>当前平台是否支持 RAW 直连</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>
    /// 把字节流直接投递到指定打印机，并**确认它真的打出来了**。
    /// </summary>
    /// <param name="printerName">Windows 打印机名</param>
    /// <param name="buffer">ESC/POS 字节</param>
    /// <param name="documentName">打印任务名（会显示在打印队列里）</param>
    /// <param name="verify">送达确认的开关与等待上限；传 null 用默认（确认，2 秒）</param>
    /// <exception cref="InvalidOperationException">打开打印机失败（多半是名字不对或脱机）</exception>
    public static PrintResult Send(
        string printerName,
        byte[] buffer,
        string documentName = "yupos 小票",
        PrintVerifyOptions? verify = null)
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

        var options = verify ?? PrintVerifyOptions.Default;
        var started = Environment.TickCount64;
        var handle = IntPtr.Zero;
        var documentStarted = false;
        var pageStarted = false;
        var jobId = 0u;

        try
        {
            if (!OpenPrinter(printerName, out handle, IntPtr.Zero))
            {
                throw new InvalidOperationException(
                    $"打开打印机「{printerName}」失败：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
            }

            // ① 预检：这台机器现在根本打不出纸，就别把字节灌进队列
            //    （灌进去的后果是队列里躺一串永远不打的作业，收银员还以为在排队）
            var before = ReadPrinterStatus(handle);

            if (!before.CanPrint)
            {
                return new PrintResult(
                    PrintDelivery.Failed,
                    false,
                    $"打印机现在打不出纸：{string.Join("；", before.Problems)}",
                    CostMs: Environment.TickCount64 - started,
                    PrinterName: printerName);
            }

            var docInfo = new DocInfo
            {
                DocumentName = documentName,
                OutputFile = null,
                DataType = "RAW"
            };

            // ② 拿到作业号：原来这个返回值被丢掉了，于是想查"这一张打完了没"都无从查起
            var startedJob = StartDocPrinter(handle, 1, ref docInfo);

            if (startedJob == 0)
            {
                throw new InvalidOperationException(
                    $"提交打印任务失败：{DescribeWin32Error(Marshal.GetLastWin32Error())}");
            }

            jobId = (uint)startedJob;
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

            // ③ 确认：作业离开队列且期间没有错误位才算"打出来了"。
            // **把作业号带回去**：过几秒还要凭它回来复核（打印机预热慢时，
            // 这里往往只能得出"已提交未确认"，纸是后来才出来的）
            return Verify(handle, jobId, options, started) with
            {
                JobId = jobId == 0 ? null : jobId,
                PrinterName = printerName
            };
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

    // ─────────────────────────── 送达确认 ───────────────────────────

    /// <summary>
    /// 事后复核一个作业（不投递，只查）。
    /// </summary>
    /// <param name="printerName">打印机名</param>
    /// <param name="jobId">当初 <see cref="Send"/> 拿到的作业号</param>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它</b>：打印机预热慢时，投递后 3 秒内作业还在队列里，
    /// 程序只能报"已提交未确认"，然后这个"未确认"就一直挂着 ——
    /// 纸其实过一会儿就出来了，但界面上还写着失败。
    /// 有了这个入口，程序可以过几秒回来问一次，纸出来了就把状态改成"已打印"。
    /// </para>
    /// <para>
    /// <b>只有"作业确实离队"才算完成</b>：<see cref="ReadJob"/> 已把
    /// 87/1784（作业不在）与其它错误（权限/RPC）分开，这里不重复判断。
    /// </para>
    /// </remarks>
    public static SpoolRecheck Probe(string printerName, uint jobId)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(printerName) || jobId == 0)
        {
            return SpoolRecheck.NotSupported;
        }

        if (!OpenPrinter(printerName, out var handle, IntPtr.Zero))
        {
            return new SpoolRecheck(false, false, 0, true, Marshal.GetLastWin32Error());
        }

        try
        {
            var job = ReadJob(handle, jobId);
            return new SpoolRecheck(!job.LookupFailed && !job.StillQueued, job.StillQueued, job.Status, job.LookupFailed, job.LastError);
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    /// <summary>轮询作业状态直到有结论（判定规则在 <see cref="SpoolJobProbe"/>）。</summary>
    private static PrintResult Verify(IntPtr handle, uint jobId, PrintVerifyOptions options, long started)
    {
        if (!options.Enabled || jobId == 0)
        {
            return new PrintResult(
                PrintDelivery.Spooled,
                false,
                "已提交给打印后台，但没开送达确认 —— 无法证明纸出来了，请看一眼",
                CostMs: Environment.TickCount64 - started);
        }

        var timeout = Math.Max(200, options.TimeoutMs);
        var waited = 0L;

        while (true)
        {
            var job = ReadJob(handle, jobId);
            var decision = SpoolJobProbe.Judge(
                job.StillQueued, job.Status, waited, timeout, job.LookupFailed);

            switch (decision)
            {
                case SpoolDecision.Confirmed:
                {
                    var cost = Environment.TickCount64 - started;
                    var after = ReadPrinterStatus(handle);

                    // 作业完成之后打印机又报警（多半是刚打完就没纸了）：
                    // 仍然算确认，但把这句附上，别让人以为一切正常
                    var note = after.CanPrint
                        ? string.Empty
                        : $"（注意：打印机现在报 {string.Join("；", after.Problems)}）";

                    return new PrintResult(
                        PrintDelivery.Confirmed,
                        false,
                        $"已确认出纸（{cost} 毫秒）{note}",
                        CostMs: cost);
                }

                case SpoolDecision.Failed:
                {
                    SpoolJobProbe.HasFatalJobStatus(job.Status, out var reason);

                    // 卡在队列里的作业要删掉：留着会挡住后面所有的单
                    TryDeleteJob(handle, jobId);

                    return new PrintResult(
                        PrintDelivery.Failed,
                        false,
                        reason,
                        CostMs: Environment.TickCount64 - started);
                }

                case SpoolDecision.Unverified:
                    return new PrintResult(
                        PrintDelivery.Spooled,
                        false,
                        job.LookupFailed
                            // 查询本身失败：说清"查不动"，别让人以为是纸慢
                            ? $"已提交，但查不动打印队列（{DescribeWin32Error(job.LastError)}）—— 请看一眼厨房有没有纸"
                            : $"已提交，但 {timeout / 1000.0:0.#} 秒内没等到打印完成的确认 —— 请看一眼厨房有没有纸",
                        CostMs: Environment.TickCount64 - started);
            }

            Thread.Sleep(PollIntervalMs);
            waited += PollIntervalMs;
        }
    }

    /// <summary>读打印机状态；读不到就返回 Unknown（按"能打"处理，不因为这个拦住出单）</summary>
    private static PrinterStatusSnapshot ReadPrinterStatus(IntPtr handle)
    {
        const int level = 2;

        if (!GetPrinter(handle, level, IntPtr.Zero, 0, out var needed) || needed <= 0)
        {
            return PrinterStatusSnapshot.Unknown;
        }

        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetPrinter(handle, level, buffer, needed, out _))
            {
                return PrinterStatusSnapshot.Unknown;
            }

            var info = Marshal.PtrToStructure<PrinterInfo2>(buffer);
            return new PrinterStatusSnapshot(info.Status, info.Attributes);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>一次作业查询的结果。</summary>
    /// <param name="StillQueued">还在队列里吗</param>
    /// <param name="Status">JOB_INFO_1.Status</param>
    /// <param name="LookupFailed">这次查询本身失败了（不是"作业结束了"）</param>
    /// <param name="LastError">失败时的 Win32 错误码</param>
    private readonly record struct JobProbe(bool StillQueued, uint Status, bool LookupFailed, int LastError);

    /// <summary>
    /// 读作业状态。
    /// </summary>
    /// <remarks>
    /// <b>关键区分</b>：<c>GetJob</c> 失败有两种完全不同的含义 ——
    /// "这个作业真的不在了"（87 / 1784，说明打完了）和
    /// "这次查不动"（权限不足 / RPC 断 / 句柄失效）。
    /// 原来两者都返回"不在队列里"，于是权限不足或打印后台重启时
    /// 程序会报"已确认出纸"，而纸其实一张都没出来。
    /// </remarks>
    private static JobProbe ReadJob(IntPtr handle, uint jobId)
    {
        const int level = 1;

        if (!GetJob(handle, jobId, level, IntPtr.Zero, 0, out var needed) || needed <= 0)
        {
            var error = Marshal.GetLastWin32Error();
            return JobMissingOrFailed(error);
        }

        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetJob(handle, jobId, level, buffer, needed, out _))
            {
                var error = Marshal.GetLastWin32Error();
                return JobMissingOrFailed(error);
            }

            var info = Marshal.PtrToStructure<JobInfo1>(buffer);
            return new JobProbe(true, info.Status, false, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>把 GetJob 的失败码翻译成"作业结束了"或"这次没查动"</summary>
    private static JobProbe JobMissingOrFailed(int error) => error switch
    {
        // 作业确实不在队列里：这才是"打完了"的正常信号
        ErrorInvalidParameter => new JobProbe(false, 0, false, error),
        ErrorInvalidJob => new JobProbe(false, 0, false, error),

        // 其余（拒绝访问 / 句柄失效 / RPC 断 / 0）一律是"查不动"，
        // 绝不能当成"打完了"
        _ => new JobProbe(false, 0, true, error)
    };

    /// <summary>把一个卡死的作业从队列里删掉（失败就算了，不影响结论）</summary>
    private static void TryDeleteJob(IntPtr handle, uint jobId)
    {
        try
        {
            SetJob(handle, jobId, 0, IntPtr.Zero, JobControlDelete);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 老系统上缺入口就算了：删不掉不影响"这张没打出来"的结论
        }
    }

    /// <summary>把 Win32 错误码转成人能读的说明（只翻译最常见的几个）</summary>
    private static string DescribeWin32Error(int code) => code switch
    {
        0 => "无错误",
        2 => "找不到打印机（打印机名拼错或未安装）",
        5 => "拒绝访问（打印后台权限不足）",
        87 => "参数无效（作业可能已经结束）",
        1801 => "打印机名无效",
        1808 => "打印机脱机或未就绪",
        1722 => "RPC 服务器不可用（打印后台服务未启动）",
        1726 => "RPC 连接失败",
        _ => $"Win32 错误 {code}"
    };
}

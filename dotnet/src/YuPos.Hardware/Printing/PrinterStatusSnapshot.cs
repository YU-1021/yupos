namespace YuPos.Hardware.Printing;

/// <summary>
/// 打印机自身的状态位（<c>PRINTER_INFO_2.Status</c> / <c>.Attributes</c>）。
/// </summary>
/// <remarks>
/// 数值取自 Windows SDK 的 <c>winspool.h</c>，不要按"看起来合理"去改 ——
/// 位错了会把"正在打印"当成"故障"，收银员于是永远打不出单。
/// </remarks>
public static class PrinterStatusBits
{
    // ── Status：**非致命**（打印机正常工作中的各种过渡态）──
    public const uint Paused = 0x0000_0001;
    public const uint PendingDeletion = 0x0000_0004;
    public const uint ManualFeed = 0x0000_0020;
    public const uint IoActive = 0x0000_0100;
    public const uint Busy = 0x0000_0200;
    public const uint Printing = 0x0000_0400;
    public const uint Waiting = 0x0000_2000;
    public const uint Processing = 0x0000_4000;
    public const uint Initializing = 0x0000_8000;
    public const uint WarmingUp = 0x0001_0000;
    public const uint TonerLow = 0x0002_0000;
    public const uint PagePunt = 0x0008_0000;
    public const uint PowerSave = 0x0100_0000;

    // ── Status：**致命**（这些位一置，纸就出不来）──
    public const uint Error = 0x0000_0002;
    public const uint PaperJam = 0x0000_0008;
    public const uint PaperOut = 0x0000_0010;
    public const uint PaperProblem = 0x0000_0040;
    public const uint Offline = 0x0000_0080;
    public const uint OutputBinFull = 0x0000_0800;
    public const uint NotAvailable = 0x0000_1000;
    public const uint NoToner = 0x0004_0000;
    public const uint UserIntervention = 0x0010_0000;
    public const uint OutOfMemory = 0x0020_0000;
    public const uint DoorOpen = 0x0040_0000;
    public const uint ServerUnknown = 0x0080_0000;
    public const uint ServerOffline = 0x0200_0000;
    public const uint DriverUpdateNeeded = 0x0400_0000;

    // ── Attributes ──
    /// <summary>"脱机使用打印机"被勾上：任务会一直趴在队列里，不会真的打</summary>
    public const uint AttributeWorkOffline = 0x0000_0400;

    /// <summary>"仅 RAW"——直连小票机常见，属于正常属性</summary>
    public const uint AttributeRawOnly = 0x0000_1000;
}

/// <summary>
/// 读取打印机状态位的纯数据快照（不含任何 Win32 调用，可单测）。
/// </summary>
/// <param name="Status">PRINTER_INFO_2.Status</param>
/// <param name="Attributes">PRINTER_INFO_2.Attributes</param>
public readonly record struct PrinterStatusSnapshot(uint Status, uint Attributes)
{
    /// <summary>拿不到状态时用它（平台不支持 / GetPrinter 失败）</summary>
    public static PrinterStatusSnapshot Unknown => new(0, 0);

    /// <summary>勾了"脱机使用打印机"</summary>
    public bool WorkOffline =>
        (Attributes & PrinterStatusBits.AttributeWorkOffline) != 0;

    /// <summary>
    /// **拦截投递**的原因：这些位一置，纸就一定出不来。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 顺序从"最具体"到"最笼统"：用户看到"缺纸"比看到"打印机错误"有用得多。
    /// </para>
    /// <para>
    /// <b>只放"确定打不出来"的位</b>。像"脱机使用"「联系不上」「驱动待更新」这类
    /// 属于 <see cref="Warnings"/>：它们可能只是状态陈旧，而打印后台往往仍能排队、
    /// 恢复后照样打出来 —— 当成硬失败拦掉会出事，见 <see cref="Warnings"/> 的说明。
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> BlockingProblems
    {
        get
        {
            var list = new List<string>();

            if ((Status & PrinterStatusBits.PaperOut) != 0)
            {
                list.Add("缺纸");
            }

            if ((Status & PrinterStatusBits.PaperJam) != 0)
            {
                list.Add("卡纸");
            }

            if ((Status & PrinterStatusBits.DoorOpen) != 0)
            {
                list.Add("盖子没关好");
            }

            if ((Status & PrinterStatusBits.Offline) != 0)
            {
                list.Add("打印机脱机（电源或数据线）");
            }

            if ((Status & PrinterStatusBits.OutputBinFull) != 0)
            {
                list.Add("出纸口满了");
            }

            if ((Status & PrinterStatusBits.NoToner) != 0)
            {
                list.Add("没有色带了");
            }

            if ((Status & PrinterStatusBits.OutOfMemory) != 0)
            {
                list.Add("打印机内存不足");
            }

            if ((Status & PrinterStatusBits.UserIntervention) != 0)
            {
                list.Add("需要人工干预（面板上有提示）");
            }

            if ((Status & PrinterStatusBits.Paused) != 0)
            {
                list.Add("打印队列被暂停了");
            }

            if ((Status & PrinterStatusBits.PendingDeletion) != 0)
            {
                list.Add("打印机正在被删除");
            }

            if ((Status & PrinterStatusBits.Error) != 0 && list.Count == 0)
            {
                list.Add("打印机报错（但没说是哪种，请看面板）");
            }

            return list;
        }
    }

    /// <summary>
    /// **只提醒、不拦截**的状态：照常投递，把原因写进结果文案。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么"脱机使用"不能拦</b>：这个属性通常由打印后台在<b>成功打印一个作业之后</b>
    /// 自动清除。如果程序一看到它就拒绝投递，就永远不会有那次成功 ——
    /// 属性永不清除，这台打印机在本机<b>永久打不出单</b>，而且界面上没有任何"强制再试一次"的出口。
    /// </para>
    /// <para>
    /// 同理，「联系不上 / 服务器离线 / 驱动待更新」是通信与维护状态，
    /// 后台往往仍能排队并在恢复后打印 —— 拦掉只会让人白等。
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var list = new List<string>();

            if (WorkOffline)
            {
                list.Add("打印机被设为「脱机使用」（仍会尝试投递）");
            }

            if ((Status & PrinterStatusBits.NotAvailable) != 0)
            {
                list.Add("打印后台联系不上打印机");
            }

            if ((Status & PrinterStatusBits.ServerUnknown) != 0 ||
                (Status & PrinterStatusBits.ServerOffline) != 0)
            {
                list.Add("打印服务器离线");
            }

            if ((Status & PrinterStatusBits.DriverUpdateNeeded) != 0)
            {
                list.Add("打印驱动需要更新");
            }

            if ((Status & PrinterStatusBits.PaperProblem) != 0)
            {
                list.Add("纸张状态异常");
            }

            return list;
        }
    }

    /// <summary>全部状态（拦截 + 提醒），只用于展示</summary>
    public IReadOnlyList<string> Problems => [.. BlockingProblems, .. Warnings];

    /// <summary>
    /// 现在能不能投递 —— <b>只看 <see cref="BlockingProblems"/></b>。
    /// </summary>
    /// <remarks>
    /// 提醒类状态不参与这个判断（原因见 <see cref="Warnings"/>）。
    /// </remarks>
    public bool CanPrint => BlockingProblems.Count == 0;

    /// <summary>状态位的原始十六进制（写进日志排障用）</summary>
    public string RawText =>
        $"Status=0x{Status:X8} Attributes=0x{Attributes:X8}";
}

/// <summary>
/// 打印作业自身的状态位（<c>JOB_INFO_1.Status</c>）。
/// </summary>
public static class SpoolJobStatusBits
{
    public const uint Paused = 0x0000_0001;
    public const uint Error = 0x0000_0002;
    public const uint Deleting = 0x0000_0004;
    public const uint Spooling = 0x0000_0008;
    public const uint Printing = 0x0000_0010;
    public const uint Offline = 0x0000_0020;
    public const uint PaperOut = 0x0000_0040;

    /// <summary>已经打出来了（部分打印机会把作业留在队列里并置这一位）</summary>
    public const uint Printed = 0x0000_0080;

    public const uint Deleted = 0x0000_0100;
    public const uint BlockedDevQ = 0x0000_0200;
    public const uint UserIntervention = 0x0000_0400;
    public const uint Restart = 0x0000_0800;

    /// <summary>已完成（同上，取决于是否保留已打印作业）</summary>
    public const uint Complete = 0x0000_1000;

    public const uint Retained = 0x0000_2000;
    public const uint RenderingLocally = 0x0000_4000;
}

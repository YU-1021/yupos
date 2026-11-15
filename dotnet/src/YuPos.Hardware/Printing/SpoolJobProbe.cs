namespace YuPos.Hardware.Printing;

/// <summary>轮询一次的结论。</summary>
public enum SpoolDecision
{
    /// <summary>还没结果，继续等</summary>
    KeepWaiting,

    /// <summary>确认打出来了</summary>
    Confirmed,

    /// <summary>明确失败（队列里带着错误位）</summary>
    Failed,

    /// <summary>等够了还是没结果 —— 不能算成功，也不能算失败</summary>
    Unverified
}

/// <summary>
/// 判定"这一张纸到底出没出来"的纯函数。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要把判定抽出来</b>：原来 <c>RawPrinter.Send</c> 只要
/// <c>WritePrinter</c> 不报错就返回"已投递" —— 那只是<b>打印后台收下了字节</b>。
/// 打印机没开机、纸抽光、勾了"脱机使用"时，后台照样收单、把作业挂在队列里，
/// 程序于是显示"已出单"，而厨房一张纸都没有。用户反馈的正是这个。
/// </para>
/// <para>
/// 真机上的 Win32 调用在 <see cref="RawPrinter"/> 里；这里是<b>纯函数</b>，
/// 所以这台机器上没有热敏打印机也能把全部判定路径测一遍。
/// </para>
/// </remarks>
public static class SpoolJobProbe
{
    /// <summary>判定一次轮询结果。</summary>
    /// <param name="jobStillQueued">这个作业还在队列里吗（<c>GetJob</c> 还找得到）</param>
    /// <param name="jobStatus">作业状态位；不在队列里时传 0</param>
    /// <param name="waitedMs">已经等了多久</param>
    /// <param name="timeoutMs">最多等多久</param>
    /// <param name="lookupFailed">
    /// 这次查询**本身失败了**（权限不足 / 后台重启 / RPC 断）。
    /// </param>
    /// <remarks>
    /// <para>
    /// 判断顺序是有讲究的：<b>先认"已完成"</b>（有些驱动会保留已打印作业并把
    /// <c>PRINTED</c> 置上，这时作业还在队列里，但纸已经出来了）。
    /// 反过来先判"还在队列"就会把这种情况当成"没打出来"，白白让人补打一张。
    /// </para>
    /// <para>
    /// <b>"查不到作业"不等于"作业打完了"</b>：这是本方法最容易写错的地方。
    /// <c>GetJob</c> 也可能因为权限不足（ERROR_ACCESS_DENIED）、打印后台服务重启
    /// （RPC 不可用）或者作业被别人从队列里删掉而失败 —— 这三种情况下纸都没出来，
    /// 判成"已确认"就是把"没打"说成"打了"。所以这里把"查询失败"单独作为一档，
    /// 等到超时仍查不动就返回 <see cref="SpoolDecision.Unverified"/>，绝不返回 Confirmed。
    /// </para>
    /// </remarks>
    public static SpoolDecision Judge(
        bool jobStillQueued,
        uint jobStatus,
        long waitedMs,
        long timeoutMs,
        bool lookupFailed = false)
    {
        if (lookupFailed)
        {
            // 先重试几次：单次 RPC 抖动不该立刻判"未确认"
            return waitedMs >= timeoutMs ? SpoolDecision.Unverified : SpoolDecision.KeepWaiting;
        }

        if (jobStillQueued &&
            (jobStatus & (SpoolJobStatusBits.Printed | SpoolJobStatusBits.Complete)) != 0)
        {
            return SpoolDecision.Confirmed;
        }

        if (!jobStillQueued)
        {
            return SpoolDecision.Confirmed;
        }

        if (HasFatalJobStatus(jobStatus, out _))
        {
            return SpoolDecision.Failed;
        }

        return waitedMs >= timeoutMs ? SpoolDecision.Unverified : SpoolDecision.KeepWaiting;
    }

    /// <summary>
    /// 作业状态位里有没有"这一张打不出来"的位；有则给出中文原因。
    /// </summary>
    /// <remarks>
    /// <b>暂停也算失败</b>：队列被暂停后作业会一直挂着，不说出来就等于
    /// "程序以为打完了、纸永远不会出来"。
    /// </remarks>
    public static bool HasFatalJobStatus(uint jobStatus, out string reason)
    {
        if ((jobStatus & SpoolJobStatusBits.PaperOut) != 0)
        {
            reason = "打印机缺纸";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.Offline) != 0)
        {
            reason = "打印机脱机";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.BlockedDevQ) != 0)
        {
            reason = "打印队列被堵住（设备无法接收数据）";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.UserIntervention) != 0)
        {
            reason = "打印机需要人工干预";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.Deleting) != 0)
        {
            reason = "作业正在被删除（不会打出来）";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.Deleted) != 0)
        {
            reason = "作业已被删除（不会打出来）";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.Paused) != 0)
        {
            reason = "打印队列被暂停";
            return true;
        }

        if ((jobStatus & SpoolJobStatusBits.Error) != 0)
        {
            reason = "打印作业报错";
            return true;
        }

        reason = string.Empty;
        return false;
    }
}

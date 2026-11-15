using YuPos.Hardware.Printing;

namespace YuPos.Tests.Printing;

/// <summary>
/// "这张纸到底出没出来"的判定规则。
/// </summary>
/// <remarks>
/// <para>
/// <b>这台机器上没有热敏打印机</b>，所以真机路径只能到现场验收。
/// 但<b>判定才是容易错的地方</b>（把"正在打印"当故障 → 永远打不出单；
/// 把"挂在队列里"当成功 → 纸没出来却显示已出），所以判定全部抽成纯函数，在这里钉死。
/// </para>
/// <para>
/// 反向验证点：把 <see cref="SpoolJobProbe.Judge"/> 里"先认已完成"的那段删掉，
/// <see cref="驱动保留了已打印作业时仍算成功"/> 必红。
/// </para>
/// </remarks>
public class SpoolJobProbeTests
{
    // ─────────────────────────── 作业轮询 ───────────────────────────

    [Fact]
    public void 作业离开队列就是打出来了()
    {
        var decision = SpoolJobProbe.Judge(jobStillQueued: false, jobStatus: 0, waitedMs: 120, timeoutMs: 2000);

        Assert.Equal(SpoolDecision.Confirmed, decision);
    }

    /// <summary>
    /// 有些驱动把已打印的作业留在队列里，只把 <c>PRINTED</c> 位置上。
    /// </summary>
    /// <remarks>
    /// 这种情况必须先判"已完成"：否则会当成"还在队列里"→ 超时 → 报"未确认"，
    /// 收银员于是补打一张，厨房多出一次菜。
    /// </remarks>
    [Fact]
    public void 驱动保留了已打印作业时仍算成功()
    {
        var printed = SpoolJobProbe.Judge(
            jobStillQueued: true,
            jobStatus: SpoolJobStatusBits.Printed,
            waitedMs: 300,
            timeoutMs: 2000);

        Assert.Equal(SpoolDecision.Confirmed, printed);

        var complete = SpoolJobProbe.Judge(
            jobStillQueued: true,
            jobStatus: SpoolJobStatusBits.Complete,
            waitedMs: 300,
            timeoutMs: 2000);

        Assert.Equal(SpoolDecision.Confirmed, complete);
    }

    [Fact]
    public void 队列里缺纸就是失败()
    {
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: true,
            jobStatus: SpoolJobStatusBits.PaperOut,
            waitedMs: 300,
            timeoutMs: 2000);

        Assert.Equal(SpoolDecision.Failed, decision);
    }

    [Fact]
    public void 正常排队还没到时间是继续等()
    {
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: true,
            jobStatus: SpoolJobStatusBits.Printing,
            waitedMs: 500,
            timeoutMs: 2000);

        Assert.Equal(SpoolDecision.KeepWaiting, decision);
    }

    /// <summary>
    /// 等够了还在队列里且没报错 —— **既不是成功也不是失败**。
    /// </summary>
    /// <remarks>
    /// 这一档最要紧：判成功就是"纸没出来还显示打了"；
    /// 判失败则会让人去补打一张可能马上要出来的单。
    /// </remarks>
    [Fact]
    public void 等够了还在队列里是未确认()
    {
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: true,
            jobStatus: SpoolJobStatusBits.Spooling,
            waitedMs: 2000,
            timeoutMs: 2000);

        Assert.Equal(SpoolDecision.Unverified, decision);
    }

    // ─────────────────────────── 致命位 ───────────────────────────

    [Theory]
    [InlineData(SpoolJobStatusBits.PaperOut, "缺纸")]
    [InlineData(SpoolJobStatusBits.Offline, "脱机")]
    [InlineData(SpoolJobStatusBits.BlockedDevQ, "堵")]
    [InlineData(SpoolJobStatusBits.UserIntervention, "人工干预")]
    [InlineData(SpoolJobStatusBits.Error, "报错")]
    [InlineData(SpoolJobStatusBits.Paused, "暂停")]
    [InlineData(SpoolJobStatusBits.Deleting, "删除")]
    public void 每个致命位都要说出来(uint status, string expected)
    {
        Assert.True(SpoolJobProbe.HasFatalJobStatus(status, out var reason));
        Assert.Contains(expected, reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 正常状态位不算失败()
    {
        var normal = SpoolJobStatusBits.Spooling | SpoolJobStatusBits.Printing;
        Assert.False(SpoolJobProbe.HasFatalJobStatus(normal, out var reason));
        Assert.Empty(reason);

        Assert.False(SpoolJobProbe.HasFatalJobStatus(0, out _));
    }

    // ───────────────────── "查不动"不等于"打完了" ─────────────────────

    /// <summary>
    /// <b>查询失败绝不能判成"已确认出纸"</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>GetJob</c> 失败有两种含义：作业真的不在了（打完了），或者
    /// "这次查不动"（权限不足 / 打印后台重启 / 句柄失效）。原来两者都返回
    /// "不在队列里"，于是纸没出来时程序也报"已确认出纸" ——
    /// 这正是本系统要消灭的那个 bug 的镜像版本。
    /// </para>
    /// <para>
    /// 反向验证点：把 <c>lookupFailed</c> 分支删掉，本组三条全红。
    /// </para>
    /// </remarks>
    [Fact]
    public void 查不动时先重试而不是判定()
    {
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: false,
            jobStatus: 0,
            waitedMs: 300,
            timeoutMs: 2000,
            lookupFailed: true);

        Assert.Equal(SpoolDecision.KeepWaiting, decision);
    }

    [Fact]
    public void 一直查不动只能报未确认()
    {
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: false,
            jobStatus: 0,
            waitedMs: 2000,
            timeoutMs: 2000,
            lookupFailed: true);

        Assert.Equal(SpoolDecision.Unverified, decision);
        Assert.NotEqual(SpoolDecision.Confirmed, decision);
    }

    [Fact]
    public void 查不动即使超时也不许判成功()
    {
        // 超时很久 + 查不动：仍然只能是"未确认"
        var decision = SpoolJobProbe.Judge(
            jobStillQueued: false,
            jobStatus: SpoolJobStatusBits.Printing,
            waitedMs: 9000,
            timeoutMs: 2000,
            lookupFailed: true);

        Assert.Equal(SpoolDecision.Unverified, decision);
    }

    // ─────────────────────────── 打印机状态 ───────────────────────────

    [Fact]
    public void 缺纸与脱机的打印机不能打印()
    {
        var paperOut = new PrinterStatusSnapshot(PrinterStatusBits.PaperOut, 0);
        Assert.False(paperOut.CanPrint);
        Assert.Contains("缺纸", paperOut.Problems);

        var offline = new PrinterStatusSnapshot(PrinterStatusBits.Offline, 0);
        Assert.False(offline.CanPrint);
        Assert.Contains("脱机", string.Join("；", offline.Problems), StringComparison.Ordinal);
    }

    /// <summary>
    /// **"脱机使用"只提醒、不拦截**。
    /// </summary>
    /// <remarks>
    /// 这个属性通常由打印后台在"成功打印一个作业"之后自动清除。
    /// 如果程序一看到它就拒绝投递，就永远不会有那次成功 —— 属性永不清除，
    /// 这台打印机在本机永久打不出单，界面上也没有"强制再试一次"的出口。
    /// 反向验证点：把它挪进 <c>BlockingProblems</c>，本用例必红。
    /// </remarks>
    [Fact]
    public void 脱机使用只提醒不拦截()
    {
        var workOffline = new PrinterStatusSnapshot(0, PrinterStatusBits.AttributeWorkOffline);

        Assert.True(workOffline.WorkOffline);

        // 不再拦投递
        Assert.True(workOffline.CanPrint);
        Assert.Empty(workOffline.BlockingProblems);

        // 但要出现在提醒里（文案仍能让人看到）
        Assert.Contains("脱机使用", string.Join("；", workOffline.Warnings), StringComparison.Ordinal);
    }

    /// <summary>
    /// **过渡态不能当故障** —— 否则打印机一忙就报错，单永远出不去。
    /// </summary>
    [Fact]
    public void 工作中的过渡态不算故障()
    {
        var busy = PrinterStatusBits.Printing
            | PrinterStatusBits.Busy
            | PrinterStatusBits.Processing
            | PrinterStatusBits.IoActive
            | PrinterStatusBits.WarmingUp;

        var snapshot = new PrinterStatusSnapshot(busy, PrinterStatusBits.AttributeRawOnly);

        Assert.True(snapshot.CanPrint, string.Join("；", snapshot.Problems));
        Assert.Empty(snapshot.Problems);
    }

    [Fact]
    public void 干净的打印机可以打印()
    {
        Assert.True(PrinterStatusSnapshot.Unknown.CanPrint);
        Assert.Empty(PrinterStatusSnapshot.Unknown.Problems);
    }

    [Fact]
    public void 状态位原文带上十六进制便于排障()
    {
        var snapshot = new PrinterStatusSnapshot(PrinterStatusBits.PaperOut, 0);

        Assert.Contains("0x", snapshot.RawText, StringComparison.Ordinal);
        Assert.Contains("Status=", snapshot.RawText, StringComparison.Ordinal);
    }
}

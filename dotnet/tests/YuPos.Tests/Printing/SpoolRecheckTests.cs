using YuPos.Hardware.Printing;

namespace YuPos.Tests.Printing;

/// <summary>
/// 事后复核的判定（<see cref="SpoolJobProbe.Recheck"/>）。
/// </summary>
/// <remarks>
/// <para>
/// 店主 2026-11-22 报的问题：打印请求发出去了，只是打印机还没响，
/// 投递那一侧等不到确认就报"失败"；过一会儿纸出来了，失败提示却一直挂着。
/// 事后复核就是"过几秒回来问一句"，这组用例把四种结论钉死。
/// </para>
/// <para>
/// <b>最容易写错也最贵的一格</b>：查不动（权限不足 / 打印后台重启）——
/// 判成"打出来了"就等于把没出的纸说成出了，厨房永远不会有人去补。
/// </para>
/// </remarks>
public class SpoolRecheckTests
{
    [Fact]
    public void 作业离开队列就是打出来了() =>
        Assert.Equal(RecheckVerdict.Delivered, SpoolJobProbe.Recheck(stillQueued: false, jobStatus: 0));

    /// <summary>有些驱动会保留已打完的作业并置上 PRINTED/COMPLETE，也要认。</summary>
    [Fact]
    public void 作业还在队列但已标记完成也算打出来了() =>
        Assert.Equal(
            RecheckVerdict.Delivered,
            SpoolJobProbe.Recheck(stillQueued: true, jobStatus: SpoolJobStatusBits.Printed));

    [Fact]
    public void 还在队列里就是还在打() =>
        Assert.Equal(RecheckVerdict.StillPrinting, SpoolJobProbe.Recheck(stillQueued: true, jobStatus: 0));

    [Theory]
    [InlineData(SpoolJobStatusBits.PaperOut)]
    [InlineData(SpoolJobStatusBits.Offline)]
    [InlineData(SpoolJobStatusBits.Paused)]
    [InlineData(SpoolJobStatusBits.Error)]
    [InlineData(SpoolJobStatusBits.Deleted)]
    public void 带错误位就是失败了(int bit) =>
        Assert.Equal(
            RecheckVerdict.Failed,
            SpoolJobProbe.Recheck(stillQueued: true, jobStatus: (uint)bit));

    /// <summary>
    /// **查不动绝不算成功**（反向验证点：把 lookupFailed 分支删掉，本组必红）。
    /// </summary>
    /// <remarks>
    /// 权限不足、打印后台服务重启、RPC 断时 <c>GetJob</c> 也会失败，
    /// 而这时纸一张都没出来 —— 判成"打出来了"最贵。
    /// </remarks>
    [Fact]
    public void 查不动既不算成功也不算失败()
    {
        Assert.Equal(
            RecheckVerdict.Unknown,
            SpoolJobProbe.Recheck(stillQueued: false, jobStatus: 0, lookupFailed: true));

        // 带着错误位也照样是"查不动"：连状态都没读到，不能拿它当结论
        Assert.Equal(
            RecheckVerdict.Unknown,
            SpoolJobProbe.Recheck(stillQueued: true, jobStatus: SpoolJobStatusBits.Error, lookupFailed: true));
    }

    /// <summary>本机不支持复核（非 Windows / 没作业号）时按"查不动"处理。</summary>
    [Fact]
    public void 不支持复核时按查不动处理()
    {
        var probe = SpoolRecheck.NotSupported;

        Assert.True(probe.LookupFailed);
        Assert.False(probe.Completed);
    }
}

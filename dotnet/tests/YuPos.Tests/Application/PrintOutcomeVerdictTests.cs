using YuPos.Application.Common;
using YuPos.Application.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印结论的归档规则（<see cref="PrintOutcome.VerdictOf"/>）与中央上报口。
/// </summary>
/// <remarks>
/// <para>
/// <b>这组用例守的是一条已经翻车过的线</b>：原来 <c>PrintOutcome</c> 只有一个
/// <c>bool Dispatched</c>，而三个返回点都写死传 <c>true</c>。结果
/// "小票没打出来"在收银页显示成"顾客小票已出"、"补打失败"被数成"补打成功"。
/// </para>
/// <para>
/// 所以这里必须把"唯一算成功的那一档"钉死：<b>只有全部送达才是 Ok</b>。
/// 反向验证：把 <see cref="PrintOutcome.Ok"/> 改回 <c>Verdict != NotDelivered</c>，用例会红。
/// </para>
/// </remarks>
public class PrintOutcomeVerdictTests
{
    [Theory]
    [InlineData(0, 0, PrintVerdict.NothingToDo)]
    [InlineData(0, 1, PrintVerdict.AllDelivered)]
    [InlineData(0, 5, PrintVerdict.AllDelivered)]
    [InlineData(1, 5, PrintVerdict.PartlyDelivered)]
    [InlineData(4, 5, PrintVerdict.PartlyDelivered)]
    [InlineData(5, 5, PrintVerdict.NotDelivered)]
    [InlineData(6, 5, PrintVerdict.NotDelivered)]
    public void 按失败张数归出结论(int failed, int total, PrintVerdict expected) =>
        Assert.Equal(expected, PrintOutcome.VerdictOf(failed, total));

    [Fact]
    public void 只有全部送达才算成功()
    {
        Assert.True(Outcome(PrintVerdict.AllDelivered).Ok);

        // 部分送达、全失败、无事可做，都不是成功
        Assert.False(Outcome(PrintVerdict.PartlyDelivered).Ok);
        Assert.False(Outcome(PrintVerdict.NotDelivered).Ok);
        Assert.False(Outcome(PrintVerdict.NothingToDo).Ok);
    }

    [Fact]
    public void 只有部分或全部失败才标红()
    {
        Assert.True(Outcome(PrintVerdict.PartlyDelivered).IsProblem);
        Assert.True(Outcome(PrintVerdict.NotDelivered).IsProblem);

        // "没有需要出的菜"是正常提示，标红会让人以为坏了
        Assert.False(Outcome(PrintVerdict.NothingToDo).IsProblem);
        Assert.False(Outcome(PrintVerdict.AllDelivered).IsProblem);
    }

    // ─────────────────────────── 上报口 ───────────────────────────

    /// <summary>
    /// 上报口没有接（null）时什么也不做，不许抛。
    /// </summary>
    /// <remarks>
    /// 生产里 Application 层不认识 App 层，装配时可能真的不接；
    /// 不接就崩的话，一笔收款会因为"没人听"而失败。
    /// </remarks>
    [Fact]
    public void 没人听时上报是空操作()
    {
        CriticalSink? sink = null;

        sink.Report(Steps.PrintKitchen, StepVerdict.Failed, "测试");
    }

    /// <summary>
    /// 上报口自己炸了，绝不能把异常抛回业务路径。
    /// </summary>
    /// <remarks>
    /// 上报发生在"钱已经收了""单已经出了"之后。它自己出错却抛出去，
    /// 界面就会显示"收款失败" —— 收银员于是再收一次，正是要消灭的事故。
    /// </remarks>
    [Fact]
    public void 上报口抛异常也不反噬业务()
    {
        CriticalSink sink = _ => throw new InvalidOperationException("告警条炸了");

        sink.Report(Steps.PayWechat, StepVerdict.Ok, "微信收款成功");
    }

    [Fact]
    public void 事件带上步骤单号与时间()
    {
        var at = new DateTime(2026, 11, 15, 12, 30, 0, DateTimeKind.Unspecified);
        var captured = new List<CriticalEvent>();

        CriticalSink sink = captured.Add;

        sink.Report(
            Steps.PaySettle,
            StepVerdict.Unknown,
            "微信已收款但记账没写进库",
            orderId: 42,
            orderNo: "Y20261115001",
            detail: "SQLite Error 5",
            now: () => at);

        var e = Assert.Single(captured);

        Assert.Equal(Steps.PaySettle, e.Step);
        Assert.Equal(StepVerdict.Unknown, e.Verdict);
        Assert.Equal(42, e.OrderId);
        Assert.Equal("Y20261115001", e.OrderNo);
        Assert.Equal("SQLite Error 5", e.Detail);
        Assert.Equal(at, e.At);
    }

    private static PrintOutcome Outcome(PrintVerdict verdict) =>
        new("kitchen", verdict, "测试", [], []);
}

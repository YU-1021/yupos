using YuPos.Application.Common;
using YuPos.Application.Printing;
using YuPos.Domain.Entities;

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
    [InlineData(0, 0, 0, PrintVerdict.NothingToDo)]
    [InlineData(1, 0, 1, PrintVerdict.AllDelivered)]
    [InlineData(5, 0, 5, PrintVerdict.AllDelivered)]
    [InlineData(4, 1, 5, PrintVerdict.PartlyDelivered)]
    [InlineData(2, 0, 5, PrintVerdict.PartlyDelivered)]

    // 全部"已提交未确认"：一张也没确认，但都进了打印后台 —— 既不是全成功也不是全失败
    [InlineData(0, 5, 5, PrintVerdict.PartlyDelivered)]

    [InlineData(0, 0, 5, PrintVerdict.NotDelivered)]
    public void 按确认与提交张数归出结论(int confirmed, int submitted, int total, PrintVerdict expected) =>
        Assert.Equal(expected, PrintOutcome.VerdictOf(confirmed, submitted, total));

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

    // ─────────────────────────── 工单状态与文案 ───────────────────────────

    /// <summary>
    /// 工单状态：只有**全部确认**才 SUCCESS，全靠"提交未确认"是 UNCONFIRMED。
    /// </summary>
    /// <remarks>
    /// 这一档是这次改造的核心：以前"后台收下字节"就写 SUCCESS，
    /// 于是队列页显示"已打印"，而厨房一张纸都没有。
    /// </remarks>
    [Theory]
    [InlineData(1, 0, 1, TicketStatus.Success)]
    [InlineData(3, 0, 3, TicketStatus.Success)]
    [InlineData(0, 1, 1, TicketStatus.Unconfirmed)]
    [InlineData(0, 3, 3, TicketStatus.Unconfirmed)]
    [InlineData(2, 1, 3, TicketStatus.Unconfirmed)]
    [InlineData(0, 0, 1, TicketStatus.Fail)]
    [InlineData(0, 0, 3, TicketStatus.Fail)]
    public void 工单状态按确认张数定(int confirmed, int submitted, int total, string expected) =>
        Assert.Equal(expected, PrintService.TicketStatusOf(confirmed, submitted, total));

    [Fact]
    public void 文案把已确认与未确认分开说()
    {
        var allConfirmed = PrintService.Describe(3, 0, 3, string.Empty);
        Assert.Contains("已确认出纸", allConfirmed, StringComparison.Ordinal);

        // 未确认的一律说成"待确认"，并说清程序会自己核对；
        // **不许说成失败** —— 那会让人去补打一张，厨房就收到两份同样的单
        var allSubmitted = PrintService.Describe(0, 3, 3, string.Empty);
        Assert.Contains("已提交待确认 3 张", allSubmitted, StringComparison.Ordinal);
        Assert.Contains("核对", allSubmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("失败", allSubmitted, StringComparison.Ordinal);

        // **不许出现"已出 3 张（已确认）"这种把未确认说成成功的措辞**
        Assert.DoesNotContain("已确认出纸", allSubmitted, StringComparison.Ordinal);

        var mixed = PrintService.Describe(1, 1, 3, "小炒肉（缺纸）");
        Assert.Contains("已确认 1 张", mixed, StringComparison.Ordinal);
        Assert.Contains("已提交待确认 1 张", mixed, StringComparison.Ordinal);
        Assert.Contains("未送达 1 张", mixed, StringComparison.Ordinal);
        Assert.Contains("小炒肉（缺纸）", mixed, StringComparison.Ordinal);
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

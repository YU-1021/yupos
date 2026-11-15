using YuPos.App.Services;
using YuPos.Application.Common;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.App.Tests;

/// <summary>
/// 告警中心：把"出了事但界面不会主动说"的东西攒到顶栏红条上。
/// </summary>
/// <remarks>
/// <para>
/// 用户的原话是"打印过程失败了，但程序已经显示打印完而无法发现"。
/// 光有服务层的判定不够 —— 判定结果必须<b>当场、显眼</b>地出现，
/// 否则收银员根本不会去翻"打印队列"那一页。
/// </para>
/// <para>
/// <b>反向验证点</b>：把 <see cref="AlertCenter.Raise"/> 里的
/// <c>NotifyChanged()</c> 去掉，<see cref="关键步骤出事会立刻通知界面"/> 必红。
/// </para>
/// </remarks>
public class AlertCenterTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>一张空库上什么都不该报 —— 假警报比没有警报更糟。</summary>
    [Fact]
    public void 没事的时候红条是空的()
    {
        using var services = _host.CreateServicesForTest();

        var snapshot = services.Alerts.Snapshot();

        Assert.False(snapshot.HasAny);
        Assert.False(snapshot.HasMoneyIssue);
        Assert.Empty(snapshot.Headline);
        Assert.Equal(0, snapshot.Total);
    }

    /// <summary>
    /// 收款结果不明（写前意图停在 WAITING）→ 红条必须出现，而且要先把钱的事摆在最前。
    /// </summary>
    [Fact]
    public void 收款结果不明时红条先报钱()
    {
        using var services = _host.CreateServicesForTest();

        var order = CreateOrder(services);

        services.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = services.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Waiting,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(DateTime.Now)
        });

        var snapshot = services.Alerts.Snapshot();

        Assert.True(snapshot.HasAny);
        Assert.True(snapshot.HasMoneyIssue);
        Assert.Equal(1, snapshot.UnknownPayments);
        Assert.Contains("收款待核对 1 笔", snapshot.Headline, StringComparison.Ordinal);

        // 红条要可点：告诉人"点这里处理"
        Assert.Contains("点这里处理", snapshot.Headline, StringComparison.Ordinal);
    }

    /// <summary>关键步骤一出声，界面要立刻知道 —— 不等切页、不等手动刷新。</summary>
    [Fact]
    public void 关键步骤出事会立刻通知界面()
    {
        using var services = _host.CreateServicesForTest();

        var fired = 0;
        services.Alerts.Changed += () => fired++;

        services.Alerts.Raise(new CriticalEvent(
            Steps.PrintKitchen,
            StepVerdict.Failed,
            OrderId: 1,
            OrderNo: "Y20261115001",
            Message: "应出 3 张，只送出 0 张",
            Detail: "打印机脱机",
            At: DateTime.Now));

        Assert.Equal(1, fired);

        var recent = Assert.Single(services.Alerts.Snapshot().RecentEvents);
        Assert.Equal(StepVerdict.Failed, recent.Verdict);
    }

    /// <summary>
    /// 最近事件只留 50 条，且新的在前。
    /// </summary>
    /// <remarks>
    /// 一晚几百单，不设上限就是内存泄漏；不按时间倒序，
    /// 自检面板顶上的就是最早那条，等于要看的东西永远在下面。
    /// </remarks>
    [Fact]
    public void 最近事件只留五十条且新的在前()
    {
        using var services = _host.CreateServicesForTest();

        for (var i = 1; i <= AlertCenter.RecentCapacity + 10; i++)
        {
            services.Alerts.Raise(new CriticalEvent(
                Steps.PrintReceipt,
                StepVerdict.Ok,
                OrderId: i,
                OrderNo: $"Y{i:D4}",
                Message: "已打消费小票",
                Detail: null,
                At: DateTime.Now));
        }

        var recent = services.Alerts.Snapshot().RecentEvents;

        Assert.Equal(AlertCenter.RecentCapacity, recent.Count);
        Assert.Equal(AlertCenter.RecentCapacity + 10, recent[0].OrderId);
    }

    /// <summary>成功的事件不该让红条亮起来（每收一笔钱闪一次红，红条就没人看了）。</summary>
    [Fact]
    public void 成功的事件不留红条()
    {
        using var services = _host.CreateServicesForTest();

        services.Alerts.Raise(new CriticalEvent(
            Steps.PayCash,
            StepVerdict.Ok,
            OrderId: 1,
            OrderNo: "Y20261115001",
            Message: "已收款",
            Detail: null,
            At: DateTime.Now));

        var snapshot = services.Alerts.Snapshot();

        // 事件本身留着（排障要看），但不产生任何"待处理"计数
        Assert.Single(snapshot.RecentEvents);
        Assert.False(snapshot.HasAny);
    }

    private static Order CreateOrder(AppServices services)
    {
        // 开单要记经手人，所以先登录（免口令时直接过）
        services.Session.SignIn();

        var dish = services.MenuAdmin.AllDishes()[0];

        var cart = new Domain.Orders.DraftCart();
        cart.SetTable("1");
        cart.AddDish(dish);

        return services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());
    }
}

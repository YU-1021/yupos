using YuPos.Application.Payments;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Application;

/// <summary>
/// 对账（<see cref="ReconciliationService"/>）：把"钱可能不对"的三种情况摆到明面上。
/// </summary>
/// <remarks>
/// <para>
/// 用户的原话是"没付款当成已付款，这是重大的错误"。单点上的守门已经做了
/// （只有明确成功才结账、结账后再自校验），这里守的是<b>全局兜底</b>：
/// 那些不会抛异常、只会安静把账记歪的情况。
/// </para>
/// <para>
/// <b>反向验证点</b>：把 <c>Mismatches</c> 里的 SQL 改成只查"没有流水"，
/// <see cref="流水金额不一致也要报出来"/> 必红。
/// </para>
/// </remarks>
public class ReconciliationTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public ReconciliationTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    private ReconciliationService Service() => new(_db.Repositories, () => _db.Now);

    // ─────────────────────────── 不误报 ───────────────────────────

    /// <summary>
    /// 一切正常时**不能有任何提醒** —— 假警报比没有警报更糟，人会把它当噪音。
    /// </summary>
    [Fact]
    public void 正常营业没有任何提醒()
    {
        // 一张今天开的挂单
        _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        // 一张今天结好账的单（流水与金额都对得上）
        var paid = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(paid.Id, _db.OperatorId);

        var problems = Service().Problems();

        Assert.Empty(problems);
    }

    // ─────────────────────────── ① 收款结果不明 ───────────────────────────

    /// <summary>
    /// 写前意图停在 WAITING（收款时断电/崩溃）：**必须报出来**，
    /// 而且要说清"去微信后台核对、别直接重收"。
    /// </summary>
    [Fact]
    public void 收款结果不明要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = _db.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Waiting,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        var problem = Assert.Single(Service().Problems());

        Assert.Equal(ReconciliationKind.PaymentUnknown, problem.Kind);
        Assert.Equal(order.Id, problem.OrderId);
        Assert.True(problem.IsMoney);
        Assert.Contains("不要直接重收", problem.Action, StringComparison.Ordinal);
    }

    /// <summary>超时没撤掉的（TIMEOUT）同样要报，它是"可能收了也可能没收"的那一档。</summary>
    [Fact]
    public void 超时未撤销的收款也要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = _db.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Timeout,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        var summary = Service().Summarize();

        Assert.Equal(1, summary.UnknownPayments);
        Assert.True(summary.HasMoneyIssue);
    }

    // ─────────────────────────── ② 挂单过夜 ───────────────────────────

    [Fact]
    public void 挂单过夜要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        // 把开单时间挪到昨天
        order.CreatedAt = AppTime.ToDbText(_db.Now.AddDays(-1));
        _db.Repositories.Orders.Update(order, order.Id);

        var problem = Assert.Single(Service().Problems());

        Assert.Equal(ReconciliationKind.OpenOrder, problem.Kind);
        Assert.False(problem.IsMoney);
        Assert.Contains("挂单没结账", problem.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── ③ 账实不符 ───────────────────────────

    /// <summary>已结账却没有成功流水 —— 最安静也最要命的一种。</summary>
    [Fact]
    public void 已结账却没有流水要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        // 把流水删掉，模拟"账记了、钱没记"
        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(order.Id));
        _db.Repositories.PayTransactions.Delete(tx.Id);

        var problem = Assert.Single(Service().Problems());

        Assert.Equal(ReconciliationKind.PaymentMismatch, problem.Kind);
        Assert.Contains("没有任何成功流水", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 流水金额不一致也要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(order.Id));
        tx.AmountCent -= 100;
        _db.Repositories.PayTransactions.Update(tx, tx.Id);

        var problem = Assert.Single(Service().Problems());

        Assert.Equal(ReconciliationKind.PaymentMismatch, problem.Kind);
        Assert.Contains("不一致", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>失败的收款流水不算"账实不符"：那本来就没收到钱。</summary>
    [Fact]
    public void 失败流水不算账实不符()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        // 多一条失败流水是常态（顾客先付失败、再付一次）
        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(order.Id));

        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = _db.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Fail,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        // 成功那条还在，多出来的失败流水不影响"账实相符"的判断
        Assert.Equal(PayStatus.Success, tx.Status);
        Assert.Empty(Service().Problems());
    }

    /// <summary>
    /// **钱进了、单没了**：订单不是已结账状态，却有一条成功流水。
    /// </summary>
    /// <remarks>
    /// 最值钱的一类账实不符（顾客付了钱，收银员误按作废 / 界面卡住时又点了作废）。
    /// "已结账的单对不上流水"那条 SQL 只看 PAID/MAKING/DONE，
    /// 这种单整体在它视野之外 —— 所以必须单独查一遍。
    /// </remarks>
    [Fact]
    public void 有成功流水但订单没结账要报出来()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        // 钱收到了（流水成功），但订单还停在待支付
        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = _db.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Success,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        var problem = Assert.Single(Service().Problems());

        Assert.Equal(ReconciliationKind.PaymentMismatch, problem.Kind);
        Assert.Contains("不是已结账状态", problem.Message, StringComparison.Ordinal);
        Assert.Contains("收到了", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>挂单过夜仍要报，但"今天开、今天挂了成功流水"那种才是钱的问题。</summary>
    [Fact]
    public void 正常挂单不因为新加的对账项误报()
    {
        _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        Assert.Empty(Service().Problems());
    }

    // ─────────────────────────── 汇总 ───────────────────────────

    [Fact]
    public void 汇总把三类分开数()
    {
        // 一张过夜挂单
        var stale = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        stale.CreatedAt = AppTime.ToDbText(_db.Now.AddDays(-1));
        _db.Repositories.Orders.Update(stale, stale.Id);

        // 一笔结果不明
        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = stale.Id,
            PayNo = _db.Orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = 100,
            Status = PayStatus.Waiting,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        var summary = Service().Summarize();

        Assert.Equal(1, summary.UnknownPayments);
        Assert.Equal(1, summary.OpenOrders);
        Assert.Equal(0, summary.Mismatches);
        Assert.Equal(2, summary.Total);
        Assert.True(summary.HasMoneyIssue);
    }
}

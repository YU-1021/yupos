using YuPos.Application.Payments;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 付款码收款编排（<see cref="PaymentService"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>测的是官方流程规则</b>（微信支付 skill：
/// <c>流程规则与测试用例/付款码支付-状态不明须查单并撤销</c>）：
/// 下单出错/没应答 → 查单 → 45 秒内继续查 → 超时撤销 → 撤销没应答再撤一次。
/// </para>
/// <para>
/// <b>两条铁律的测试重点</b>：
/// </para>
/// <list type="bullet">
///   <item>只有明确成功才结账 —— "不确定"绝不能把订单标记成已付款（那等于白送菜）</item>
///   <item>撤销之后必须再查一次 —— 撤的同时顾客付款成功是真实存在的竞态</item>
/// </list>
/// <para>
/// 等待用注入的 <c>delay</c> 直接跳过，测试不真的睡 45 秒。
/// </para>
/// </remarks>
public class PaymentServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly List<string> _progress = [];

    public PaymentServiceTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    /// <summary>造一张金额末位可控的单（场景由单号末位决定）</summary>
    /// <param name="tableNo">桌号</param>
    /// <param name="people">就餐人数（0 = 不限）</param>
    private Order Open(string tableNo = "6", long people = 0)
    {
        var cart = new Domain.Orders.DraftCart();
        cart.SetTable(tableNo);
        cart.SetPeopleCount(people);
        cart.AddDish(_db.Dish("小炒肉"));
        cart.AddDish(_db.Dish("米饭"));

        return _db.Orders.CreateOrder(cart, _db.OperatorId);
    }

    /// <summary>把订单号末位改造成想要的场景（模拟通道按末位出牌）</summary>
    private void ForceScenario(long orderId, char lastDigit)
    {
        var order = _db.Repositories.Orders.GetByKey(orderId)!;
        order.OrderNo = order.OrderNo[..^1] + lastDigit;
        _db.Repositories.Orders.Update(order, orderId);
    }

    private PaymentService Create(IMicropayChannel? channel = null, string? shopName = null) =>
        new(
            _db.Repositories,
            _db.Orders,
            channel ?? new MockMicropayChannel(),
            () => _db.Now,
            (_, _) => Task.CompletedTask,
            shopName: () => shopName);

    private const string ValidCode = "134567890123456789";

    [Fact]
    public async Task 下单直接成功就算收到钱()
    {
        var order = Open();
        ForceScenario(order.Id, '0');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Paid, result.Status);

        var paid = _db.Orders.GetDetail(order.Id)!.Order;
        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.Equal(PaymentMethod.WxMicropay, paid.PayMethod);

        // 流水记了微信单号，对账要用
        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(PaymentMethod.WxMicropay, tx.Method);
        Assert.NotNull(tx.TransactionId);
        Assert.Equal(PayStatus.Success, tx.Status);
    }

    /// <summary>余额不足是**明确失败**：不能结账，也不要傻等 45 秒。</summary>
    [Fact]
    public async Task 明确失败不结账()
    {
        var order = Open();
        ForceScenario(order.Id, '2');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Failed, result.Status);
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);

        // 写前意图会留下一行（WAITING → FAIL），但**绝不能有成功流水**。
        // 原来这里断言的是"一行都没有"——那是写前意图加进来之前的事实，
        // 而现在"留着一行失败"才是对的：它能证明我们确实问过微信。
        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(PayStatus.Fail, tx.Status);
        Assert.Equal(order.Id, tx.OrderId);
    }

    /// <summary>先"支付中"、查单后成功 —— 这是最常见的一条路。</summary>
    [Fact]
    public async Task 支付中经查单确认成功()
    {
        var order = Open();
        ForceScenario(order.Id, '1');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Paid, result.Status);
        Assert.Equal(OrderStatus.Paid, _db.Orders.GetDetail(order.Id)!.Order.Status);
    }

    /// <summary>下单没应答但钱其实收到了 —— 必须靠查单救回来，绝不能当成失败。</summary>
    [Fact]
    public async Task 下单超时但查单确认成功()
    {
        var order = Open();
        ForceScenario(order.Id, '5');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Paid, result.Status);
        Assert.Equal(OrderStatus.Paid, _db.Orders.GetDetail(order.Id)!.Order.Status);
    }

    /// <summary>45 秒都不明确 → 撤销 → 没收到钱，可以换方式重收。</summary>
    [Fact]
    public async Task 一直不明确就撤销()
    {
        var order = Open();
        ForceScenario(order.Id, '3');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Reversed, result.Status);

        // 撤销之后**没收到钱**：订单必须还是待支付
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);

        // 流水留在那里，但状态必须是"已撤销"，绝不能是成功
        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(PayStatus.Reversed, tx.Status);
    }

    /// <summary>
    /// 撤不掉的必须转人工核对 —— 这时**可能其实已经收到钱了**，不能让收银员盲目重收。
    /// </summary>
    [Fact]
    public async Task 撤销无应答转人工核对()
    {
        var order = Open();
        ForceScenario(order.Id, '4');

        var result = await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.ManualCheck, result.Status);
        Assert.True(result.NeedsManualCheck);
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);
    }

    /// <summary>没有商户证书时根本撤不了，直接转人工核对（不要假装撤成功了）。</summary>
    [Fact]
    public async Task 没有撤销能力时转人工核对()
    {
        var order = Open();
        ForceScenario(order.Id, '3');

        var result = await Create(new MockMicropayChannel { CanReverse = false })
            .CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.ManualCheck, result.Status);
        Assert.Contains("后台", result.Message, StringComparison.Ordinal);
    }

    /// <summary>每次调用都落 <c>pay_log</c>：排障全靠它。</summary>
    [Fact]
    public async Task 每次调用都留痕()
    {
        var order = Open();
        ForceScenario(order.Id, '3');

        await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        var logs = _db.Repositories.PayLogs.All();

        Assert.Contains(logs, l => l.Api == "micropay");
        Assert.Contains(logs, l => l.Api == "orderquery");
        Assert.Contains(logs, l => l.Api == "reverse");
    }

    [Fact]
    public async Task 付款码格式不对直接拒绝()
    {
        var order = Open();

        var result = await Create().CollectAsync(order.Id, "abc", _db.OperatorId);

        Assert.Equal(CollectStatus.Failed, result.Status);
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);

        // 连微信都不该调用
        Assert.Empty(_db.Repositories.PayLogs.All());
    }

    [Fact]
    public async Task 已结账的单不能再收一次()
    {
        var order = Open();
        ForceScenario(order.Id, '0');

        await Create().CollectAsync(order.Id, ValidCode, _db.OperatorId);

        await Assert.ThrowsAsync<YuPos.Domain.DomainStateException>(
            () => Create().CollectAsync(order.Id, ValidCode, _db.OperatorId));
    }

    // ─────────────────── 微信账单上的商品描述 ───────────────────

    /// <summary>记下请求体的假通道（收款结果仍由 Mock 决定）</summary>
    private sealed class BodySpy : IMicropayChannel
    {
        private readonly IMicropayChannel _inner = new MockMicropayChannel();

        public string? Body { get; private set; }

        public bool CanReverse => _inner.CanReverse;

        public Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken)
        {
            Body = request.Body;
            return _inner.MicropayAsync(request, cancellationToken);
        }

        public Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken) =>
            _inner.QueryAsync(outTradeNo, cancellationToken);

        public Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken) =>
            _inner.ReverseAsync(outTradeNo, cancellationToken);
    }

    /// <summary>
    /// 商品描述是「店名 + 消费」，<b>不带人数</b>。
    /// </summary>
    /// <remarks>
    /// 这行字会出现在顾客的微信账单上。写人数是店里的记账习惯，
    /// 不该漏到顾客那边；"消费 4 人"读起来更像"卖了 4 个人"。
    /// </remarks>
    [Fact]
    public async Task 商品描述是店名加消费且不带人数()
    {
        var order = Open(people: 4);
        ForceScenario(order.Id, '0');

        var spy = new BodySpy();
        var result = await Create(spy, "老王大排档").CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Paid, result.Status);
        Assert.Equal("老王大排档消费", spy.Body);
    }

    /// <summary>
    /// 没配店名（或配置是空白）时退回中性的「消费」。
    /// </summary>
    /// <remarks>
    /// 不能再写死"大排档消费"：这套程序是发给别人用的，
    /// 写死等于别人家的顾客在账单上看到我们的店名。
    /// </remarks>
    [Fact]
    public async Task 没配店名时商品描述退回消费()
    {
        var order = Open();
        ForceScenario(order.Id, '0');

        var spy = new BodySpy();
        await Create(spy, "   ").CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal("消费", spy.Body);
    }

    /// <summary>店名被填成一大段字时截断，描述不许无限长</summary>
    [Fact]
    public async Task 店名过长时商品描述会被截断()
    {
        var order = Open();
        ForceScenario(order.Id, '0');

        var spy = new BodySpy();
        var longName = new string('店', 100);
        await Create(spy, longName).CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.NotNull(spy.Body);
        Assert.Equal(new string('店', 32) + "消费", spy.Body);
    }
}

using YuPos.Application.Payments;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Payments;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Application;

/// <summary>
/// 收款这条路上的"记账完整性"：写前意图、结账失败的保护、结账后的自校验。
/// </summary>
/// <remarks>
/// <para>
/// <b>守的是最贵的一类错</b>：微信已经收了钱，程序却说"收款失败"
/// （收银员于是再收一次，顾客被扣两次）；或者钱收了、账没记上，
/// 事后对账差一笔却查不出为什么。
/// </para>
/// <para>
/// 反向验证点：把 <c>PaymentService.Settle</c> 里的 try/catch 去掉，
/// <see cref="结账写库失败时不报收款失败而是转人工核对"/> 必红（会抛异常）。
/// </para>
/// </remarks>
public class SettleIntegrityTests : IDisposable
{
    private const string ValidCode = "134567890123456789";

    private readonly TempDatabase _db = new();

    public SettleIntegrityTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    private Order Open() => _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

    // ─────────────────────────── 结账失败的保护 ───────────────────────────

    /// <summary>
    /// 微信确认收款、但结账写库抛异常（作废竞态 / 锁超时 / 磁盘满）时：
    /// <b>必须报"已收款未记账"并叫人别重收</b>，绝不能报"收款失败"。
    /// </summary>
    /// <remarks>
    /// 用"通道回调里把订单作废"来制造这个异常：它和收银员手快点作废是同一个竞态，
    /// 而且不需要伪造数据库故障。
    /// </remarks>
    [Fact]
    public async Task 结账写库失败时不报收款失败而是转人工核对()
    {
        var order = Open();

        // 通道一被调用就先把单作废 —— 微信那边随后仍返回成功
        var channel = new SuccessThenBreakChannel(() => _db.Orders.Cancel(order.Id, "客人临时走了", _db.OperatorId));

        var result = await Create(channel).CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.PaidNotSettled, result.Status);
        Assert.True(result.NeedsManualCheck);

        // 文案必须明确"别重收"，否则收银员第一反应就是再收一次
        Assert.Contains("不要再收一次", result.Message, StringComparison.Ordinal);

        // 订单不能变成已付款（没记上账）
        Assert.Equal(OrderStatus.Cancelled, _db.Orders.GetDetail(order.Id)!.Order.Status);

        // 意图行要留成 TIMEOUT + SETTLE_FAILED：对账靠它把人叫过去核对
        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(PayStatus.Timeout, tx.Status);
        Assert.Equal("SETTLE_FAILED", tx.ErrCode);
        Assert.Equal(order.Id, tx.OrderId);

        // 而且绝不能再出现第二条"成功"流水
        Assert.DoesNotContain(
            _db.Repositories.PayTransactions.All(),
            t => t.Status == PayStatus.Success);
    }

    // ─────────────────────────── 写前意图 ───────────────────────────

    /// <summary>
    /// 一次收款只留**一条**流水：写前意图那一行被改成成功，而不是再插一行。
    /// </summary>
    /// <remarks>
    /// 两条流水会让对账把同一笔钱数两次，营业额凭空多一笔。
    /// </remarks>
    [Fact]
    public async Task 收款成功只留一条流水且金额一致()
    {
        var order = Open();
        var channel = new SuccessThenBreakChannel(beforeSuccess: null);

        var result = await Create(channel).CollectAsync(order.Id, ValidCode, _db.OperatorId);

        Assert.Equal(CollectStatus.Paid, result.Status);

        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(PayStatus.Success, tx.Status);
        Assert.Equal(order.TotalCent, tx.AmountCent);
        Assert.Equal(order.Id, tx.OrderId);
        Assert.NotNull(tx.FinishedAt);

        // 结账后的自校验也必须通过
        var check = SettleVerifier.Verify(_db.Repositories, order.Id, tx.PayNo);
        Assert.True(check.Ok, check.Message);
    }

    /// <summary>
    /// 付款码只留后 4 位，**绝不存全码**。
    /// </summary>
    [Fact]
    public async Task 付款码只留后四位()
    {
        var order = Open();

        await Create(new SuccessThenBreakChannel(beforeSuccess: null))
            .CollectAsync(order.Id, ValidCode, _db.OperatorId);

        var tx = Assert.Single(_db.Repositories.PayTransactions.All());

        Assert.Equal("6789", tx.AuthCodeTail);
        Assert.DoesNotContain(ValidCode, tx.AuthCodeTail!, StringComparison.Ordinal);
    }

    // ─────────────────────────── 结账后自校验 ───────────────────────────

    [Fact]
    public void 现金结账后自校验通过()
    {
        var order = Open();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(order.Id));

        var check = SettleVerifier.Verify(_db.Repositories, order.Id, tx.PayNo);
        Assert.True(check.Ok, check.Message);
    }

    [Fact]
    public void 流水金额与实收不一致要报出来()
    {
        var order = Open();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(order.Id));
        tx.AmountCent += 100;
        _db.Repositories.PayTransactions.Update(tx, tx.Id);

        var check = SettleVerifier.Verify(_db.Repositories, order.Id, tx.PayNo);

        Assert.False(check.Ok);
        Assert.Contains("不一致", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 找不到流水要报出来()
    {
        var order = Open();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var check = SettleVerifier.Verify(_db.Repositories, order.Id, "根本不存在的流水号");

        Assert.False(check.Ok);
        Assert.Contains("没有留下流水", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 流水挂错订单要报出来()
    {
        var first = Open();
        var second = Open();

        _db.Orders.CheckoutCash(first.Id, _db.OperatorId);

        var tx = Assert.Single(_db.Repositories.PayTransactions.ListByOrder(first.Id));

        // 拿第一单的流水去核第二单
        var check = SettleVerifier.Verify(_db.Repositories, second.Id, tx.PayNo);

        Assert.False(check.Ok);
    }

    [Fact]
    public void 没结账的订单自校验不通过()
    {
        var order = Open();
        var payNo = _db.Orders.NextPayNo();

        var check = SettleVerifier.Verify(_db.Repositories, order.Id, payNo);

        Assert.False(check.Ok);
        Assert.Contains("不是已结账", check.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── 实扣金额不许被覆盖 ───────────────────────────

    /// <summary>
    /// **微信实扣金额与当前应收不一致时必须拒绝落账**（S8）。
    /// </summary>
    /// <remarks>
    /// 收款要查单轮询几十秒，这期间完全可能有人退菜/加菜。原来结账用的是
    /// "此刻重读的应收"，还把它覆盖回流水 —— 于是"微信扣 100、账上记 80"，
    /// 而且事后两套自校验比的都是这两个被改过的数，查不出来。
    /// 反向验证点：把 CheckoutWechat 里的金额比对删掉，本用例必红。
    /// </remarks>
    [Fact]
    public void 实扣金额与当前应收不一致时拒绝落账()
    {
        var order = Open();

        // 造一条"已经向微信提交过 80 元"的意图行（订单此刻应收更多）
        var payNo = _db.Orders.NextPayNo();
        _db.Repositories.PayTransactions.Insert(new PayTransaction
        {
            OrderId = order.Id,
            PayNo = payNo,
            Method = PaymentMethod.WxMicropay,
            AmountCent = 8000,
            Status = PayStatus.Waiting,
            OutTradeNo = order.OrderNo,
            CreatedAt = AppTime.ToDbText(_db.Now)
        });

        var ex = Assert.Throws<DomainStateException>(
            () => _db.Orders.CheckoutWechat(order.Id, "4200000", _db.OperatorId, payNo));

        Assert.Contains("不一致", ex.Message, StringComparison.Ordinal);

        // 订单必须还是待支付（不许拿错金额落账）
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);

        // 流水金额也没被改（它是唯一的对账锚点）
        var tx = _db.Repositories.PayTransactions.GetByPayNo(payNo)!;
        Assert.Equal(8000, tx.AmountCent);
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    private PaymentService Create(IMicropayChannel channel) =>
        new(
            _db.Repositories,
            _db.Orders,
            channel,
            () => _db.Now,
            (_, _) => Task.CompletedTask);

    /// <summary>
    /// 一被调用就返回"收款成功"的通道；可选在成功之前先做一件事
    /// （用来制造"钱收了、记账却失败了"的竞态）。
    /// </summary>
    private sealed class SuccessThenBreakChannel(Action? beforeSuccess) : IMicropayChannel
    {
        public bool CanReverse => true;

        public Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken)
        {
            beforeSuccess?.Invoke();
            return Task.FromResult(Success());
        }

        public Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken) =>
            Task.FromResult(Success());

        public Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken) =>
            throw new NotSupportedException("这个用例不该走到撤销");

        private static MicropayCall Success() => new(
            new WxPayResponse(
                ReturnCode: "SUCCESS",
                ReturnMsg: "OK",
                ResultCode: "SUCCESS",
                ErrCode: null,
                ErrCodeDes: null,
                TradeType: "MICROPAY",
                TransactionId: "4200001234202611150000000001"),
            RawRequest: "{}",
            RawResponse: "{}",
            HttpStatus: 200,
            CostMs: 12);
    }
}

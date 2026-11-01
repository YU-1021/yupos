using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Payments;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Payments;

/// <summary>一次付款码请求。</summary>
/// <param name="OutTradeNo">商户订单号（= 本地单号，同时是微信 out_trade_no）</param>
/// <param name="TotalCent">金额（分）</param>
/// <param name="AuthCode">顾客付款码（18 位数字，以 10~15 开头）</param>
/// <param name="Body">商品描述（小票上看得到）</param>
public sealed record MicropayRequest(string OutTradeNo, long TotalCent, string AuthCode, string Body);

/// <summary>
/// 一次调用的原始结果（**原样留着**，用于 <c>pay_log</c> 留痕与事后排障）。
/// </summary>
/// <param name="Response">已解析出的最小字段集</param>
/// <param name="RawRequest">原始请求（凭据要脱敏）</param>
/// <param name="RawResponse">原始响应</param>
/// <param name="HttpStatus">HTTP 状态码；网络异常时为 0</param>
/// <param name="CostMs">耗时</param>
/// <param name="TransportError">网络层错误（超时/连不上）；成功通信时为 null</param>
/// <param name="TradeState">查单返回的交易状态（SUCCESS / USERPAYING / NOTPAY …）</param>
/// <param name="TradeStateDesc">交易状态说明</param>
public sealed record MicropayCall(
    WxPayResponse Response,
    string? RawRequest,
    string? RawResponse,
    long HttpStatus,
    long CostMs,
    string? TransportError = null,
    string? TradeState = null,
    string? TradeStateDesc = null);

/// <summary>
/// 微信付款码通道（**协议无关**）。
/// </summary>
/// <remarks>
/// <para>
/// 抽象成这样是为了让"付了没有"的判定逻辑只写一遍：
/// APIv2（XML + MD5/HMAC-SHA256）与 APIv3（JSON + RSA 签名）只差在传输层，
/// 而<b>状态不明的处理流程完全一样</b>（见 <see cref="PaymentService"/>）。
/// </para>
/// <para>
/// 三个动作对应微信的三个接口：下单 / 查单 / 撤销。
/// </para>
/// </remarks>
public interface IMicropayChannel
{
    /// <summary>是否具备撤销条件（有商户证书才调得动撤销接口）</summary>
    bool CanReverse { get; }

    Task<MicropayCall> MicropayAsync(MicropayRequest request, CancellationToken cancellationToken);

    Task<MicropayCall> QueryAsync(string outTradeNo, CancellationToken cancellationToken);

    Task<MicropayCall> ReverseAsync(string outTradeNo, CancellationToken cancellationToken);
}

/// <summary>收款结果。</summary>
/// <param name="Status">最终状态</param>
/// <param name="Message">可直接给收银员看的中文说明</param>
/// <param name="Order">成功时的订单</param>
/// <param name="NeedsManualCheck">是否必须人工到微信后台核对</param>
public sealed record CollectResult(
    CollectStatus Status,
    string Message,
    Order? Order = null,
    bool NeedsManualCheck = false);

public enum CollectStatus
{
    /// <summary>收到钱并已结账</summary>
    Paid,

    /// <summary>明确失败（顾客余额不足、码过期等），**没收到钱**</summary>
    Failed,

    /// <summary>结果不明且已撤销，**没收到钱**</summary>
    Reversed,

    /// <summary>结果不明、撤不了，必须人工核对 —— 也可能其实已经收到钱了</summary>
    ManualCheck
}

/// <summary>
/// 付款码收款编排：下单 → （状态不明）查单 → 撤销 → 再查。
/// </summary>
/// <remarks>
/// <para>
/// <b>流程按官方规则实现</b>（微信支付 skill
/// <c>流程规则与测试用例/付款码支付-状态不明须查单并撤销</c>）：
/// </para>
/// <list type="number">
///   <item>下单返回系统错误、或网络原因没收到应答 → <b>先查单</b></item>
///   <item>查单也出错/没应答 → <b>再查</b></item>
///   <item>45 秒内仍不明确 → 继续查；超过 45 秒仍不明确 → <b>撤销</b></item>
///   <item>撤销没应答 → <b>用原商户订单号再撤一次</b></item>
/// </list>
///
/// <para>
/// <b>两条铁律</b>：
/// </para>
/// <list type="bullet">
///   <item><b>只有明确的成功才结账</b>。任何"不确定"都不许把订单标记成已付款 ——
///     那等于白送一份菜。</item>
///   <item><b>撤销之后必须再查一次</b>。撤销请求发出后顾客正好付款成功的竞态是真实存在的，
///     撤完就当作没收到钱会漏收（钱在微信那边、货已经出了）。</item>
/// </list>
/// </remarks>
public sealed class PaymentService
{
    private readonly Repositories _repos;
    private readonly Orders.OrderService _orders;
    private readonly IMicropayChannel _channel;
    private readonly Func<DateTime> _now;
    private readonly Func<long, CancellationToken, Task> _delay;

    private const string ApiMicropay = "micropay";
    private const string ApiQuery = "orderquery";
    private const string ApiReverse = "reverse";

    public PaymentService(
        Repositories repositories,
        Orders.OrderService orders,
        IMicropayChannel channel,
        Func<DateTime>? now = null,
        Func<long, CancellationToken, Task>? delay = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _now = now ?? (() => AppTime.Now);
        _delay = delay ?? ((ms, ct) => Task.Delay((int)ms, ct));
    }

    /// <summary>
    /// 收一笔付款码的钱。
    /// </summary>
    /// <param name="orderId">本地订单</param>
    /// <param name="authCode">顾客付款码</param>
    /// <param name="operatorId">收款人</param>
    /// <param name="progress">进度提示（给收银员看"正在查单…"）</param>
    /// <param name="cancellationToken">取消（收银员关掉页面时用）</param>
    /// <remarks>
    /// 流程见类注释：下单 → 状态不明就查单（3 秒一次、最长 45 秒）→ 仍不明就撤销 → 撤销后再查一次。
    /// 只有**明确收到钱**才会结账。
    /// </remarks>
    public async Task<CollectResult> CollectAsync(
        long orderId,
        string authCode,
        long operatorId,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        if (detail.Order.Status != OrderStatus.Pending)
        {
            throw new DomainStateException(
                $"订单当前是「{OrderStateMachine.TextOf(detail.Order.Status)}」，不能再次收款");
        }

        if (!AuthCode.TryNormalize(authCode, out var code, out var codeMessage))
        {
            return new CollectResult(CollectStatus.Failed, codeMessage);
        }

        var request = new MicropayRequest(
            detail.Order.OrderNo,
            detail.Order.TotalCent,
            code,
            $"大排档消费 {detail.Order.PeopleCount} 人");

        // ── 第 1 步：下单 ──
        progress?.Invoke("正在向微信发起扣款…");
        var call = await CallAsync(ApiMicropay, detail.Order.OrderNo, () => _channel.MicropayAsync(request, cancellationToken))
            .ConfigureAwait(false);

        // 网络层没收到应答 = 状态不明（绝不能当成失败）
        var outcome = call.TransportError is not null
            ? new MicropayOutcome(MicropayKind.NeedQuery, null, "没有收到微信的应答，正在查单确认…")
            : MicropayClassifier.Classify(call.Response);

        if (outcome.Kind == MicropayKind.Success)
        {
            return Settle(detail.Order, call.Response.TransactionId, operatorId, "微信收款成功");
        }

        if (outcome.Kind == MicropayKind.Fail)
        {
            return new CollectResult(CollectStatus.Failed, outcome.Message);
        }

        // ── 第 2 步：状态不明 → 查单（每 3 秒，最长 45 秒）──
        progress?.Invoke("等待顾客输入支付密码…");

        var startedAt = _now();
        var elapsed = 0L;

        while (!MicropayPollPolicy.IsTimedOut(elapsed))
        {
            await _delay(MicropayPollPolicy.IntervalMs, cancellationToken).ConfigureAwait(false);
            elapsed += MicropayPollPolicy.IntervalMs;

            progress?.Invoke($"正在确认支付结果…（{elapsed / 1000} 秒）");

            var query = await CallAsync(ApiQuery, detail.Order.OrderNo, () => _channel.QueryAsync(detail.Order.OrderNo, cancellationToken))
                .ConfigureAwait(false);

            var queryOutcome = QueryOutcomeOf(query);

            if (queryOutcome.Kind == QueryKind.Success)
            {
                return Settle(detail.Order, query.Response.TransactionId, operatorId, "微信收款成功（查单确认）");
            }

            if (queryOutcome.Kind == QueryKind.Failed)
            {
                return new CollectResult(CollectStatus.Failed, queryOutcome.Message);
            }

            // 查单本身出错（系统错误/网络）→ 继续查，这正是官方要求的"再查"
        }

        // ── 第 3 步：等够了还不明确 → 撤销 ──
        return await ReverseAndVerifyAsync(detail.Order, operatorId, startedAt, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 撤销并**再查一次确认**（撤销请求与顾客付款成功存在竞态）。
    /// </summary>
    private async Task<CollectResult> ReverseAndVerifyAsync(
        Order order,
        long operatorId,
        DateTime startedAt,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var elapsedMs = (long)(_now() - startedAt).TotalMilliseconds;

        if (MicropayPollPolicy.DecideOnTimeout(_channel.CanReverse) == TimeoutAction.ManualCheck)
        {
            return new CollectResult(
                CollectStatus.ManualCheck,
                "没等到微信的支付结果，也没有商户证书可以自动撤销。"
                + "请到微信商户后台确认这一单是否已付款，再决定是否重新收款",
                NeedsManualCheck: true);
        }

        // 微信要求支付后至少 15 秒才允许撤销，提前调会被拒
        var wait = MicropayPollPolicy.WaitBeforeReverseMs(elapsedMs);
        if (wait > 0)
        {
            await _delay(wait, cancellationToken).ConfigureAwait(false);
        }

        progress?.Invoke("超时未确认，正在撤销这笔交易…");

        var call = await CallAsync(ApiReverse, order.OrderNo, () => _channel.ReverseAsync(order.OrderNo, cancellationToken))
            .ConfigureAwait(false);

        // 撤销没收到应答 → 用原商户订单号再撤一次（官方要求）
        if (call.TransportError is not null)
        {
            progress?.Invoke("撤销没有应答，正在重试撤销…");
            call = await CallAsync(ApiReverse, order.OrderNo, () => _channel.ReverseAsync(order.OrderNo, cancellationToken))
                .ConfigureAwait(false);
        }

        // **撤销之后必须再查一次**：撤的同时顾客可能刚付款成功
        progress?.Invoke("正在确认撤销结果…");
        var verify = await CallAsync(ApiQuery, order.OrderNo, () => _channel.QueryAsync(order.OrderNo, cancellationToken))
            .ConfigureAwait(false);

        if (QueryOutcomeOf(verify).Kind == QueryKind.Success)
        {
            return Settle(order, verify.Response.TransactionId, operatorId, "微信收款成功（撤销前已付款）");
        }

        return call.TransportError is null
            ? new CollectResult(CollectStatus.Reversed, "微信侧没有收到这笔钱（已撤销），可以换一种收款方式或让顾客重试")
            : new CollectResult(
                CollectStatus.ManualCheck,
                "撤销没拿到应答。请到微信商户后台确认这一单是否已付款",
                NeedsManualCheck: true);
    }

    /// <summary>确认收到钱 → 结账并记流水</summary>
    private CollectResult Settle(Order order, string? wxTransactionId, long operatorId, string message) =>
        new(CollectStatus.Paid, $"{message}　{order.OrderNo}", _orders.CheckoutWechat(order.Id, wxTransactionId, operatorId));

    /// <summary>
    /// 用查单接口的字段判定状态。
    /// </summary>
    /// <remarks>
    /// <b>网络没应答 = 不明确，不是失败</b>：查询失败时判失败会真的丢钱
    /// （钱可能已经到账，货却被放走了）。
    /// </remarks>
    private static OrderQueryOutcome QueryOutcomeOf(MicropayCall call) =>
        call.TransportError is not null
            ? new OrderQueryOutcome(QueryKind.Inconclusive, null, "查单没有应答，继续确认…")
            : OrderQueryClassifier.Classify(
                call.Response.ReturnCode,
                call.TradeState,
                call.TradeStateDesc,
                call.Response.ErrCode);

    /// <summary>调一次通道并落 <c>pay_log</c>（每次调用都留痕，排障全靠它）</summary>
    private async Task<MicropayCall> CallAsync(string api, string outTradeNo, Func<Task<MicropayCall>> call)
    {
        var startedAt = _now();

        MicropayCall result;

        try
        {
            result = await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 网络层炸了也算"没收到应答"，绝不能让它冒充成功
            result = new MicropayCall(
                default,
                null,
                ex.Message,
                0,
                (long)(_now() - startedAt).TotalMilliseconds,
                ex.GetType().Name);
        }

        RecordLog(api, outTradeNo, result);
        return result;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "留痕失败不能影响收款判断：宁可少一条日志，也不能因为写日志让一笔款收不进来。")]
    private void RecordLog(string api, string outTradeNo, MicropayCall call)
    {
        try
        {
            _repos.PayLogs.Insert(new PayLog
            {
                OutTradeNo = outTradeNo,
                Api = api,
                RequestXml = call.RawRequest,
                ResponseXml = call.RawResponse,
                HttpStatus = call.HttpStatus,
                CostMs = call.CostMs,
                Ok = call.TransportError is null && call.Response.ResultCode == "SUCCESS",
                ErrCode = call.TransportError ?? call.Response.ErrCode,
                CreatedAt = AppTime.ToDbText(_now())
            });
        }
        catch
        {
            // 留痕失败不能影响收款判断
        }
    }
}

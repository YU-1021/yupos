using System.Diagnostics.CodeAnalysis;
using YuPos.Application.Common;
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
    ManualCheck,

    /// <summary>
    /// 微信**已经收到钱**，但结账没写进库。
    /// </summary>
    /// <remarks>
    /// 这一档必须单独存在：它既不是"收款失败"（钱已经在我们这边），
    /// 也不是"成功"（账上没有这一单）。收银员看到它时<b>绝对不能重新收款</b>，
    /// 否则同一个顾客被扣两次。
    /// </remarks>
    PaidNotSettled
}

/// <summary>
/// 付款码收款编排：写意图 → 下单 → （状态不明）查单 → 撤销 → 再查 → 落定 → 自校验。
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
/// <b>三条铁律</b>：
/// </para>
/// <list type="number">
///   <item><b>只有明确的成功才结账</b>。任何"不确定"都不许把订单标记成已付款 ——
///     那等于白送一份菜。</item>
///   <item><b>撤销之后必须再查一次</b>。撤销请求发出后顾客正好付款成功的竞态是真实存在的，
///     撤完就当作没收到钱会漏收（钱在微信那边、货已经出了）。</item>
///   <item><b>调微信之前先落"写前意图"</b>（2026-11-15 加）。在
///     <c>pay_transaction</c> 里先写一行 <c>WAITING</c>，再发请求。
///     断电/崩溃/拔网线都会留下这一行，重启后就能看见"有一笔钱不知道收没收到"。
///     没有它的年代，那种情况库里干干净净，谁也不知道发生过什么。</item>
/// </list>
/// </remarks>
public sealed class PaymentService
{
    private readonly Repositories _repos;
    private readonly Orders.OrderService _orders;
    private readonly IMicropayChannel _channel;
    private readonly Func<DateTime> _now;
    private readonly Func<long, CancellationToken, Task> _delay;
    private readonly CriticalSink? _sink;
    private readonly Func<string?>? _shopName;

    private const string ApiMicropay = "micropay";
    private const string ApiQuery = "orderquery";
    private const string ApiReverse = "reverse";

    /// <summary>商品描述里店名最多留几个字（微信描述上限 128 字符，收据上太多也显示不下）</summary>
    private const int MaxShopNameLength = 32;

    public PaymentService(
        Repositories repositories,
        Orders.OrderService orders,
        IMicropayChannel channel,
        Func<DateTime>? now = null,
        Func<long, CancellationToken, Task>? delay = null,
        CriticalSink? sink = null,
        Func<string?>? shopName = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _now = now ?? (() => AppTime.Now);
        _delay = delay ?? ((ms, ct) => Task.Delay((int)ms, ct));
        _sink = sink;
        _shopName = shopName;
    }

    /// <summary>
    /// 微信账单上给顾客看的那行商品描述。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 写成「店名 + 消费」，例如「老王大排档消费」。
    /// </para>
    /// <para>
    /// <b>不写人数</b>：那是店里的记录，不是账目；顾客在微信里看到
    /// "大排档消费 0 人"只会觉得这店很奇怪。
    /// </para>
    /// <para>
    /// <b>不写死"大排档"</b>：这套程序是发给别人用的，店名在设置里，
    /// 写死就等于每个店家的顾客都在账单上看到别人的店名。
    /// 店名没配（空）时退回中性的「消费」。
    /// </para>
    /// </remarks>
    private string DescribeOrder()
    {
        var shop = (_shopName?.Invoke() ?? string.Empty).Trim();

        if (shop.Length == 0)
        {
            return "消费";
        }

        // 店名被填成一大段字时截断：描述是给人看的一行，不是公告栏
        if (shop.Length > MaxShopNameLength)
        {
            shop = shop[..MaxShopNameLength];
        }

        return shop + "消费";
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
    /// 流程见类注释：写意图 → 下单 → 状态不明就查单（3 秒一次、最长 45 秒）→ 仍不明就撤销 → 撤销后再查一次。
    /// 只有**明确收到钱**才会结账。
    /// <para>
    /// <b>这个方法里刻意不写 <c>ConfigureAwait(false)</c></b>：它中间要 <c>await</c> 网络与
    /// 3 秒间隔，而 await 之后紧接着写 <c>pay_transaction</c>（<see cref="Settle"/> /
    /// <see cref="Finish"/>）。本项目所有数据库访问都必须在**界面线程**上
    /// （仓储里那句 <c>AssertSameThread</c> 就是拦这个的）。加了 <c>ConfigureAwait(false)</c>
    /// 之后 continuation 会落到线程池，第一笔收款就会抛"跨线程访问"。
    /// HTTP 调用内部的 <c>ConfigureAwait(false)</c> 保留在通道层 —— 那里不碰库。
    /// </para>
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

        // ── 第 0 步：写前意图 ──
        // 这一行要在**发请求之前**落库。写不进去就别去要钱：
        // 没有留痕的收款，出事后一分证据都没有。
        var intent = BeginIntent(detail.Order, code, operatorId);

        var request = new MicropayRequest(
            detail.Order.OrderNo,
            detail.Order.TotalCent,
            code,
            DescribeOrder());

        // ── 第 1 步：下单 ──
        progress?.Invoke("正在向微信发起扣款…");
        var call = await CallAsync(ApiMicropay, detail.Order.OrderNo, () => _channel.MicropayAsync(request, cancellationToken));

        // 网络层没收到应答 = 状态不明（绝不能当成失败）
        var outcome = call.TransportError is not null
            ? new MicropayOutcome(MicropayKind.NeedQuery, null, "没有收到微信的应答，正在查单确认…")
            : MicropayClassifier.Classify(call.Response);

        if (outcome.Kind == MicropayKind.Success)
        {
            return Settle(detail.Order, intent, call.Response.TransactionId, operatorId, "微信收款成功");
        }

        if (outcome.Kind == MicropayKind.Fail)
        {
            return Finish(
                intent,
                CollectStatus.Failed,
                outcome.Message,
                PayStatus.Fail,
                call.Response.ErrCode);
        }

        // ── 第 2 步：状态不明 → 查单（每 3 秒，最长 45 秒）──
        progress?.Invoke("等待顾客输入支付密码…");

        var startedAt = _now();
        var elapsed = 0L;

        while (!MicropayPollPolicy.IsTimedOut(elapsed))
        {
            await _delay(MicropayPollPolicy.IntervalMs, cancellationToken);
            elapsed += MicropayPollPolicy.IntervalMs;

            progress?.Invoke($"正在确认支付结果…（{elapsed / 1000} 秒）");

            var query = await CallAsync(ApiQuery, detail.Order.OrderNo, () => _channel.QueryAsync(detail.Order.OrderNo, cancellationToken));

            var queryOutcome = QueryOutcomeOf(query);

            if (queryOutcome.Kind == QueryKind.Success)
            {
                return Settle(detail.Order, intent, query.Response.TransactionId, operatorId, "微信收款成功（查单确认）");
            }

            if (queryOutcome.Kind == QueryKind.Failed)
            {
                return Finish(intent, CollectStatus.Failed, queryOutcome.Message, PayStatus.Fail, query.Response.ErrCode);
            }

            // 查单本身出错（系统错误/网络）→ 继续查，这正是官方要求的"再查"
        }

        // ── 第 3 步：等够了还不明确 → 撤销 ──
        return await ReverseAndVerifyAsync(detail.Order, intent, operatorId, startedAt, progress, cancellationToken);
    }

    /// <summary>
    /// 撤销并**再查一次确认**（撤销请求与顾客付款成功存在竞态）。
    /// </summary>
    private async Task<CollectResult> ReverseAndVerifyAsync(
        Order order,
        PayTransaction intent,
        long operatorId,
        DateTime startedAt,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var elapsedMs = (long)(_now() - startedAt).TotalMilliseconds;

        if (MicropayPollPolicy.DecideOnTimeout(_channel.CanReverse) == TimeoutAction.ManualCheck)
        {
            return Finish(
                intent,
                CollectStatus.ManualCheck,
                "没等到微信的支付结果，也没有商户证书可以自动撤销。"
                + "请到微信商户后台确认这一单是否已付款，再决定是否重新收款",
                PayStatus.Timeout,
                errCode: "NO_CERT_FOR_REVERSE",
                needsManualCheck: true);
        }

        // 微信要求支付后至少 15 秒才允许撤销，提前调会被拒
        var wait = MicropayPollPolicy.WaitBeforeReverseMs(elapsedMs);
        if (wait > 0)
        {
            await _delay(wait, cancellationToken);
        }

        progress?.Invoke("超时未确认，正在撤销这笔交易…");

        var call = await CallAsync(ApiReverse, order.OrderNo, () => _channel.ReverseAsync(order.OrderNo, cancellationToken));

        // 撤销没收到应答 → 用原商户订单号再撤一次（官方要求）
        if (call.TransportError is not null)
        {
            progress?.Invoke("撤销没有应答，正在重试撤销…");
            call = await CallAsync(ApiReverse, order.OrderNo, () => _channel.ReverseAsync(order.OrderNo, cancellationToken));
        }

        // **撤销之后必须再查一次**：撤的同时顾客可能刚付款成功
        progress?.Invoke("正在确认撤销结果…");
        var verify = await CallAsync(ApiQuery, order.OrderNo, () => _channel.QueryAsync(order.OrderNo, cancellationToken));

        if (QueryOutcomeOf(verify).Kind == QueryKind.Success)
        {
            return Settle(order, intent, verify.Response.TransactionId, operatorId, "微信收款成功（撤销前已付款）");
        }

        return call.TransportError is null
            ? Finish(
                intent,
                CollectStatus.Reversed,
                "微信侧没有收到这笔钱（已撤销），可以换一种收款方式或让顾客重试",
                PayStatus.Reversed,
                call.Response.ErrCode)
            : Finish(
                intent,
                CollectStatus.ManualCheck,
                "撤销没拿到应答。请到微信商户后台确认这一单是否已付款",
                PayStatus.Timeout,
                call.TransportError,
                needsManualCheck: true);
    }

    // ─────────────────────────── 写前意图 ───────────────────────────

    /// <summary>
    /// 在调微信**之前**落一行 <c>WAITING</c> 的流水（"我们要过这笔钱了"）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 它的唯一用途是<b>事后救命</b>：收款过程中断电、崩溃、拔网线时，
    /// 库里会留着这一行 <c>WAITING</c>。对账（<c>ReconciliationService</c>）
    /// 把它列成"这笔钱结果不明，去微信后台核对" —— 而在此之前，
    /// 这种情况什么痕迹都不会留下。
    /// </para>
    /// <para>
    /// <b>写不进去就不去要钱</b>：宁可这一次没收到，也不要收了一笔查无对证的款。
    /// </para>
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "意图行写不进去时必须中止收款，并把原因翻译成业务异常给收银员看；"
                        + "这里接住所有异常正是为了保护「钱」这条路径。")]
    private PayTransaction BeginIntent(Order order, string authCode, long operatorId)
    {
        var at = AppTime.ToDbText(_now());

        var intent = new PayTransaction
        {
            OrderId = order.Id,
            PayNo = _orders.NextPayNo(),
            Method = PaymentMethod.WxMicropay,
            AmountCent = order.TotalCent,
            Status = PayStatus.Waiting,
            OutTradeNo = order.OrderNo,
            TradeType = "MICROPAY",
            // 付款码只留后 4 位，绝不存全码
            AuthCodeTail = authCode.Length <= 4 ? authCode : authCode[^4..],
            OperatorId = operatorId,
            CreatedAt = at,
            UpdatedAt = at
        };

        try
        {
            intent.Id = _repos.PayTransactions.Insert(intent);
            return intent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _sink.Report(
                Steps.PayWechat,
                StepVerdict.Failed,
                $"写不上收款记录，已中止（**没有**向微信发起扣款）：{ex.Message}",
                order.Id,
                order.OrderNo,
                ex.GetType().Name,
                _now);

            throw new DomainStateException(
                $"写不上收款记录，已中止（没有向微信发起扣款）：{ex.Message}");
        }
    }

    /// <summary>
    /// 回写意图行的状态与原因。
    /// </summary>
    /// <remarks>
    /// <b>回写失败只记日志、不改变结论</b>：结论来自微信的应答，
    /// 而不是"我们有没有把日志写好"。为了日志把一次明确的失败报成成功，
    /// 或者把一次成功报成失败（等于让收银员再收一次），都是更坏的结果。
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "回写流水失败不能让收款结论变形：宁可少一条状态，也不能让钱算错。")]
    private void MarkIntent(
        PayTransaction intent,
        string payStatus,
        string? errCode = null,
        string? errCodeDes = null,
        string? transactionId = null)
    {
        var at = AppTime.ToDbText(_now());

        try
        {
            intent.Status = payStatus;

            if (errCode is not null)
            {
                intent.ErrCode = errCode;
            }

            if (errCodeDes is not null)
            {
                intent.ErrCodeDes = errCodeDes;
            }

            if (transactionId is not null)
            {
                intent.TransactionId = transactionId;
            }

            if (payStatus is PayStatus.Success or PayStatus.Fail or PayStatus.Timeout or PayStatus.Reversed)
            {
                intent.FinishedAt = at;
            }

            intent.UpdatedAt = at;

            _repos.PayTransactions.Update(intent, intent.Id);
        }
        catch
        {
            // 见方法注释
        }
    }

    /// <summary>把一个"没收到钱"的结论落定：回写意图 → 上报 → 返回。</summary>
    private CollectResult Finish(
        PayTransaction intent,
        CollectStatus status,
        string message,
        string payStatus,
        string? errCode,
        bool needsManualCheck = false)
    {
        MarkIntent(intent, payStatus, errCode);

        _sink.Report(
            Steps.PayWechat,
            StepOf(status),
            message,
            intent.OrderId,
            intent.OutTradeNo,
            errCode,
            _now);

        return new CollectResult(status, message, NeedsManualCheck: needsManualCheck);
    }

    /// <summary>
    /// 确认收到钱 → 结账 → **落库后再校验一遍**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原来这里直接 <c>_orders.CheckoutWechat(...)</c>，异常会冲出 <c>CollectAsync</c>：
    /// 微信那边钱已经收了，界面却显示"收款失败" —— 收银员于是再收一次，
    /// 顾客被扣两次。现在接住它，报成 <see cref="CollectStatus.PaidNotSettled"/>。
    /// </para>
    /// <para>
    /// 结账成功之后还要 <see cref="SettleVerifier"/> 复查一遍订单与流水：
    /// "写进去了"和"写对了"是两件事。
    /// </para>
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "微信已收款时任何写库异常都必须转成「待人工核对」，绝不能让异常冒到界面变成「收款失败」。")]
    private CollectResult Settle(
        Order order,
        PayTransaction intent,
        string? wxTransactionId,
        long operatorId,
        string message)
    {
        Order paid;

        try
        {
            paid = _orders.CheckoutWechat(order.Id, wxTransactionId, operatorId, intent.PayNo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MarkIntent(intent, PayStatus.Timeout, errCode: "SETTLE_FAILED", errCodeDes: ex.Message);

            var text = "微信已经收到这笔钱，但结账没写进库（" + ex.Message + "）。"
                + "**请不要再收一次** —— 到「自检面板」按提示处理，或到微信商户后台核对这一单。";

            _sink.Report(Steps.PaySettle, StepVerdict.Unknown, text, order.Id, order.OrderNo, ex.GetType().Name, _now);

            return new CollectResult(CollectStatus.PaidNotSettled, text, NeedsManualCheck: true);
        }

        var check = SettleVerifier.Verify(_repos, order.Id, intent.PayNo);

        if (!check.Ok)
        {
            _sink.Report(
                Steps.PaySettle,
                StepVerdict.Unknown,
                $"结账已提交，但账实核对没通过：{check.Message}。请到自检面板核对",
                order.Id,
                paid.OrderNo,
                check.Message,
                _now);

            return new CollectResult(
                CollectStatus.PaidNotSettled,
                $"微信已收款，记账也已写入，但账实核对没通过（{check.Message}）。请到「自检面板」核对，不要重复收款",
                paid,
                NeedsManualCheck: true);
        }

        _sink.Report(Steps.PaySettle, StepVerdict.Ok, $"{message}　{paid.OrderNo}", order.Id, paid.OrderNo, null, _now);

        return new CollectResult(CollectStatus.Paid, $"{message}　{paid.OrderNo}", paid);
    }

    private static StepVerdict StepOf(CollectStatus status) => status switch
    {
        CollectStatus.Paid => StepVerdict.Ok,
        CollectStatus.Failed => StepVerdict.Failed,
        CollectStatus.Reversed => StepVerdict.Failed,
        CollectStatus.PaidNotSettled => StepVerdict.Unknown,
        _ => StepVerdict.Unknown
    };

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
            result = await call();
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

    [SuppressMessage(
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
                Ok = call.TransportError is null && call.Response.ResultCode == WxReturnCode.Success,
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

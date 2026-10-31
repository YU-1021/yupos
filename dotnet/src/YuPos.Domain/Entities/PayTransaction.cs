namespace YuPos.Domain.Entities;

/// <summary>支付流水状态。</summary>
public static class PayStatus
{
    public const string Init = "INIT";
    public const string Waiting = "WAITING";
    public const string Success = "SUCCESS";
    public const string Fail = "FAIL";

    /// <summary>等待超时（且未能撤销），需要人工核对微信后台</summary>
    public const string Timeout = "TIMEOUT";

    /// <summary>已撤销</summary>
    public const string Reversed = "REVERSED";
}

/// <summary>
/// 支付流水。对应表 <c>pay_transaction</c>。
/// </summary>
public sealed class PayTransaction
{
    public long Id { get; set; }

    public long OrderId { get; set; }

    /// <summary>本地支付流水号，唯一（与订单号不同，一单可能多次尝试收款）</summary>
    public string PayNo { get; set; } = string.Empty;

    /// <summary>支付方式，见 <see cref="PaymentMethod"/></summary>
    public string Method { get; set; } = string.Empty;

    public long AmountCent { get; set; }

    /// <summary>状态，见 <see cref="PayStatus"/></summary>
    public string Status { get; set; } = PayStatus.Init;

    /// <summary>微信商户订单号（下单时由本地订单号派生）</summary>
    public string? OutTradeNo { get; set; }

    /// <summary>微信支付订单号（成功后才有）</summary>
    public string? TransactionId { get; set; }

    /// <summary>交易类型：MICROPAY 被扫 / NATIVE 主扫（后者已停用，历史行仍在）</summary>
    public string? TradeType { get; set; }

    /// <summary>NATIVE 返回的二维码链接（历史字段）</summary>
    public string? CodeUrl { get; set; }

    /// <summary>微信侧交易状态：SUCCESS / USERPAYING / NOTPAY / PAYERROR / CLOSED / REVOKED</summary>
    public string? TradeState { get; set; }

    public string? ErrCode { get; set; }

    public string? ErrCodeDes { get; set; }

    /// <summary>付款码只保留后 4 位，绝不存全码</summary>
    public string? AuthCodeTail { get; set; }

    public long? OperatorId { get; set; }

    /// <summary>历史字段：静态码人工确认的操作员。新版不再写入</summary>
    public long? ConfirmedBy { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string? FinishedAt { get; set; }

    public string? UpdatedAt { get; set; }
}

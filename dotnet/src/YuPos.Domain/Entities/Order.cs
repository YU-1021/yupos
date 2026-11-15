namespace YuPos.Domain.Entities;

/// <summary>订单状态。落库值就是这些字符串，不要改成 C# 风格枚举名（旧库与旧版程序都按这个读）。</summary>
public static class OrderStatus
{
    public const string Pending = "PENDING";
    public const string Paid = "PAID";
    public const string Making = "MAKING";
    public const string Done = "DONE";
    public const string Cancelled = "CANCELLED";
}

/// <summary>支付方式。已移除的「静态码-人工确认」不再产生，但历史行可能仍是旧值。</summary>
/// <remarks>
/// 类名用 <c>PaymentMethod</c> 而非 <c>PayMethod</c>：后者与 <see cref="Order.PayMethod"/>
/// 属性同名会造成引用歧义（<c>PayMethod.Cash</c> 会被解析成属性）。
/// 实体上的属性名保持 <c>PayMethod</c>，因为那是这张表最自然的叫法。
/// </remarks>
public static class PaymentMethod
{
    public const string Cash = "CASH";
    public const string WxMicropay = "WX_MICROPAY";

    /// <summary>历史值：顾客扫店内静态码 + 收银员人工确认。只用于读历史数据</summary>
    public const string LegacyWxStaticManual = "WX_STATIC_MANUAL";
}

/// <summary>
/// 订单。对应表 <c>"order"</c>（SQL 里是保留字，必须加引号）。
/// </summary>
public sealed class Order
{
    public long Id { get; set; }

    /// <summary>本地单号，同时作为微信 <c>out_trade_no</c>。唯一</summary>
    public string OrderNo { get; set; } = string.Empty;

    /// <summary>桌号 / 牌号。只收纯数字，留空表示打包带走</summary>
    public string? TableNo { get; set; }

    public long PeopleCount { get; set; }

    /// <summary>应收，单位「分」</summary>
    public long TotalCent { get; set; }

    /// <summary>实收，单位「分」</summary>
    public long PaidCent { get; set; }

    /// <summary>
    /// 让价（优惠）金额，单位「分」。恒等于 <see cref="TotalCent"/> - <see cref="PaidCent"/>。
    /// </summary>
    /// <remarks>
    /// <b>为什么单独存一列</b>：优惠一直只是"实收比应收少多少"这个差值，
    /// 没有字段也没有原因。店主想知道"这个月让了多少"只能自己拿应收减实收；
    /// 以后一旦有别的减项（抹零、赠菜、平台补贴），这个差值就说不清是谁了。
    /// 落库时由收款路径算好写入，读的地方不必再猜。
    /// </remarks>
    public long DiscountCent { get; set; }

    /// <summary>状态，见 <see cref="OrderStatus"/></summary>
    public string Status { get; set; } = OrderStatus.Pending;

    /// <summary>支付方式，见 <see cref="PaymentMethod"/>；未收款时为空</summary>
    public string? PayMethod { get; set; }

    /// <summary>开单操作员</summary>
    public long? OperatorId { get; set; }

    /// <summary>历史字段：曾用于静态码人工确认。新版不再写入</summary>
    public long? ConfirmedBy { get; set; }

    /// <summary>整单备注（忌口等）</summary>
    public string? Remark { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string? PaidAt { get; set; }

    public string? DoneAt { get; set; }

    public string? CancelledAt { get; set; }

    public string? CancelReason { get; set; }

    public string? UpdatedAt { get; set; }
}

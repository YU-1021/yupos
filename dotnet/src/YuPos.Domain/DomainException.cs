namespace YuPos.Domain;

/// <summary>领域规则被违反时抛出的异常基类。</summary>
/// <remarks>
/// <para>
/// 领域层用异常表达"这个操作不允许"，而不是返回错误码 ——
/// 因为调用方（界面、将来的平板端、脚本）如果可以选择忽略返回值，就一定会有人忽略。
/// 异常逼着调用方处理。
/// </para>
/// <para>
/// <see cref="Code"/> 是给上层做映射用的稳定标识（旧版 Node 的错误码沿用同一套字符串，
/// 这样界面文案与日志格式不用改）。
/// </para>
/// </remarks>
public abstract class DomainException : Exception
{
    protected DomainException(string code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    /// <summary>稳定错误码，例如 <c>PAY_STATE_ERROR</c></summary>
    public string Code { get; }
}

/// <summary>入参不合法（份数、金额、桌号等）。对应旧版的 BAD_REQUEST。</summary>
public sealed class DomainValidationException : DomainException
{
    public const string ErrorCode = "BAD_REQUEST";

    public DomainValidationException(string message, Exception? inner = null)
        : base(ErrorCode, message, inner)
    {
    }
}

/// <summary>订单当前状态不允许这个操作（如已收款还想改单）。对应旧版的 PAY_STATE_ERROR。</summary>
public class DomainStateException : DomainException
{
    public const string ErrorCode = "PAY_STATE_ERROR";

    public DomainStateException(string message, Exception? inner = null)
        : base(ErrorCode, message, inner)
    {
    }
}

/// <summary>
/// 非法的订单状态迁移。
/// </summary>
/// <remarks>
/// 单独一个类型是为了让上层能区分"状态机拒绝"与"其它状态问题"：
/// 前者是程序逻辑错误（应该是 bug），后者是正常的业务拒绝。
/// </remarks>
public sealed class InvalidOrderTransitionException : DomainStateException
{
    public InvalidOrderTransitionException(string from, string to)
        : base($"订单状态不能从「{Describe(from)}」变成「{Describe(to)}」")
    {
        From = from;
        To = to;
    }

    public string From { get; }

    public string To { get; }

    private static string Describe(string status) => status switch
    {
        Entities.OrderStatus.Pending => "待支付",
        Entities.OrderStatus.Paid => "已支付",
        Entities.OrderStatus.Making => "制作中",
        Entities.OrderStatus.Done => "已完成",
        Entities.OrderStatus.Cancelled => "已取消",
        _ => status
    };
}

/// <summary>找不到目标（订单、明细行、菜品等）。对应旧版的 NOT_FOUND。</summary>
public sealed class DomainNotFoundException : DomainException
{
    public const string ErrorCode = "NOT_FOUND";

    public DomainNotFoundException(string message)
        : base(ErrorCode, message)
    {
    }
}

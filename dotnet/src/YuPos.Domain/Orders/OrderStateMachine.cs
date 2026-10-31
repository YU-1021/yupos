using YuPos.Domain.Entities;

namespace YuPos.Domain.Orders;

/// <summary>
/// 订单状态机。
///
/// <para><b>为什么要有它</b>：旧版把 <c>status == "PAID"</c> 这类判断散落在十几个文件里，
/// 既没法一眼看清"哪些状态迁移是允许的"，也没法拦住非法迁移
/// （例如把已收款的单改回待支付）。这里把合法迁移集中成一张表，非法迁移直接抛异常。</para>
///
/// <para><b>状态含义</b></para>
/// <list type="table">
///   <item><term>PENDING</term><description>待支付（唯一可以改单的状态）</description></item>
///   <item><term>PAID</term><description>已支付</description></item>
///   <item><term>MAKING</term><description>制作中</description></item>
///   <item><term>DONE</term><description>已完成（终态）</description></item>
///   <item><term>CANCELLED</term><description>已取消/作废（终态）</description></item>
/// </list>
///
/// <para>
/// <b>关于 MAKING / DONE</b>：旧版界面其实从不设置这两个状态（只有现金收款会置 PAID），
/// 但状态值会出现在历史数据里，所以保留并在状态机中给出合法路径，
/// 供将来做"传菜/出餐看板"时使用。
/// </para>
/// </summary>
public static class OrderStateMachine
{
    private static readonly IReadOnlyDictionary<string, string[]> Allowed =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // 待支付：可以收款，也可以整单作废
            [OrderStatus.Pending] = [OrderStatus.Paid, OrderStatus.Cancelled],

            // 已支付：进入制作、或直接标记完成
            [OrderStatus.Paid] = [OrderStatus.Making, OrderStatus.Done],

            // 制作中：只能标记完成
            [OrderStatus.Making] = [OrderStatus.Done],

            // 终态：不能再变
            [OrderStatus.Done] = [],
            [OrderStatus.Cancelled] = []
        };

    /// <summary>所有已知状态</summary>
    public static IReadOnlyCollection<string> KnownStatuses => Allowed.Keys.ToArray();

    /// <summary>该状态是否是终态（不能再迁移）</summary>
    public static bool IsTerminal(string status) =>
        Allowed.TryGetValue(status, out var next) && next.Length == 0;

    /// <summary>
    /// 该状态是否允许改单（加菜/退菜/改桌号/改备注/作废）。
    /// </summary>
    /// <remarks>
    /// 只有待支付能改：已收款的单再改，就会出现"账已收、单还在变"，
    /// 对账时无法解释。要调整必须先走退款/撤销。
    /// </remarks>
    public static bool IsEditable(string status) =>
        string.Equals(status, OrderStatus.Pending, StringComparison.Ordinal);

    public static bool CanTransition(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            // 同状态"迁移"不算迁移：幂等允许，避免重复点保存报错
            return true;
        }

        return Allowed.TryGetValue(from, out var next) &&
               next.Contains(to, StringComparer.Ordinal);
    }

    /// <summary>
    /// 状态的中文显示名。
    /// </summary>
    /// <remarks>
    /// 界面上给收银员看的文案不能出现 <c>PENDING</c> 这种裸英文 ——
    /// 收银员不该被要求记住内部状态码。放在领域层是为了让
    /// 界面、日志、报错信息用同一套叫法。
    /// </remarks>
    public static string TextOf(string? status) => status switch
    {
        OrderStatus.Pending => "待支付",
        OrderStatus.Paid => "已支付",
        OrderStatus.Making => "制作中",
        OrderStatus.Done => "已完成",
        OrderStatus.Cancelled => "已作废",
        _ => status ?? string.Empty
    };

    /// <summary>校验迁移是否合法，非法则抛出 <see cref="InvalidOrderTransitionException"/></summary>
    public static void EnsureCanTransition(string from, string to)
    {
        if (!Allowed.ContainsKey(from))
        {
            throw new DomainValidationException($"未知的订单状态：{from}");
        }

        if (!Allowed.ContainsKey(to))
        {
            throw new DomainValidationException($"未知的订单状态：{to}");
        }

        if (!CanTransition(from, to))
        {
            throw new InvalidOrderTransitionException(from, to);
        }
    }

    /// <summary>
    /// 断言订单当前可改单，否则抛出带明确文案的状态异常。
    /// </summary>
    public static void EnsureEditable(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (string.Equals(order.Status, OrderStatus.Cancelled, StringComparison.Ordinal))
        {
            throw new DomainStateException("订单已作废，无法修改");
        }

        if (!IsEditable(order.Status))
        {
            throw new DomainStateException("订单已收款，不能改单；如需调整请先退款或撤销");
        }
    }
}

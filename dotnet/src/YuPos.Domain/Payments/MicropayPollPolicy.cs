namespace YuPos.Domain.Payments;

/// <summary>轮询超时后该怎么办。</summary>
public enum TimeoutAction
{
    /// <summary>可以撤销：等够最短等待时间后调撤销接口</summary>
    Reverse,

    /// <summary>无法撤销（缺商户证书）：只能提示人工到微信后台核对</summary>
    ManualCheck
}

/// <summary>
/// 付款码支付的轮询策略：3 秒一次、最长 45 秒。
///
/// <para>
/// <b>为什么是 45 秒</b>：顾客在手机上输支付密码一般 5~15 秒。
/// 超过 45 秒基本可以认为"这笔收不到了"，继续等会让收银员和后面排队的客人一起干等。
/// </para>
///
/// <para>
/// <b>为什么要"等够 15 秒再撤销"</b>：微信文档要求支付后至少 15 秒才允许撤销，
/// 提前调用会被拒。而现实中又存在"撤销请求发出后顾客正好付款成功"的竞态 ——
/// 所以撤销之后<b>必须再查一次</b>确认，不能撤销完就当作没收到钱
/// （见 <see cref="ShouldVerifyAfterReverse"/>）。
/// </para>
/// </summary>
public static class MicropayPollPolicy
{
    /// <summary>查询间隔</summary>
    public const int IntervalMs = 3000;

    /// <summary>总超时</summary>
    public const int TimeoutMs = 45000;

    /// <summary>撤销前的最短等待（微信要求）</summary>
    public const int ReverseMinDelayMs = 15000;

    /// <summary>已等待时间是否超过总超时</summary>
    public static bool IsTimedOut(long elapsedMs) => elapsedMs >= TimeoutMs;

    /// <summary>距离满足"撤销前最短等待"还差多少毫秒；已满足返回 0</summary>
    public static int WaitBeforeReverseMs(long elapsedMs)
    {
        var remaining = ReverseMinDelayMs - elapsedMs;
        return remaining > 0 ? (int)Math.Min(remaining, int.MaxValue) : 0;
    }

    /// <summary>
    /// 超时后决定是撤销还是转人工核对。
    /// </summary>
    /// <param name="canReverse">
    /// 是否具备撤销条件（配置了商户 API 证书，或处于模拟模式）。
    /// 没有证书就调不了 <c>/secapi/pay/reverse</c>。
    /// </param>
    public static TimeoutAction DecideOnTimeout(bool canReverse) =>
        canReverse ? TimeoutAction.Reverse : TimeoutAction.ManualCheck;

    /// <summary>
    /// 撤销之后是否必须再查一次确认。
    /// </summary>
    /// <remarks>
    /// 永远是 true。理由：撤销与顾客付款之间存在竞态 ——
    /// 撤销请求发出的同一瞬间客人可能正好付成功。
    /// 若撤销后不再确认，就会出现"系统认为没收到钱、客人账单上却扣了款"，
    /// 这是最难解释也最伤客人的一类事故。
    /// </remarks>
    public static bool ShouldVerifyAfterReverse() => true;

    /// <summary>下一个查询间隔（固定间隔，便于收银员预期进度）</summary>
    public static int NextDelayMs(long elapsedMs)
    {
        var remaining = TimeoutMs - elapsedMs;
        if (remaining <= 0)
        {
            return 0;
        }

        return (int)Math.Min(IntervalMs, remaining);
    }
}

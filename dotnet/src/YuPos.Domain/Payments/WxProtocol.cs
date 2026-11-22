namespace YuPos.Domain.Payments;

/// <summary>
/// 微信支付 v2 的 <c>return_code</c> / <c>result_code</c> 取值。
/// </summary>
/// <remarks>
/// <b>为什么要具名</b>：这两个字段的 <c>"SUCCESS"</c> 与 <c>trade_state</c> 的
/// <c>"SUCCESS"</c> 值一模一样，但**含义完全不同** ——
/// <c>return_code=SUCCESS</c> 只代表"通信成功"，订单成没成要看 <c>result_code</c>，
/// 支付成没成还要再看 <c>trade_state</c>。
/// 三处都写字面量时，看代码的人分不清自己在比哪一种，
/// 而写错一个（比如拿 <c>return_code</c> 当支付成功）就是"没付款显示已付款"。
/// 拆成两个类型之后，比的是什么在代码里就写着了。
/// </remarks>
public static class WxReturnCode
{
    /// <summary>通信成功</summary>
    public const string Success = "SUCCESS";

    /// <summary>通信失败（排错从这里开始，不要看 result_code）</summary>
    public const string Fail = "FAIL";
}

/// <summary>
/// 微信支付 v2 的 <c>trade_state</c> 取值 —— <b>这一个才代表钱到账了</b>。
/// </summary>
public static class WxTradeState
{
    /// <summary>支付成功</summary>
    public const string Success = "SUCCESS";

    /// <summary>用户支付中（要接着轮询，不能当成功也不能当失败）</summary>
    public const string UserPaying = "USERPAYING";
}

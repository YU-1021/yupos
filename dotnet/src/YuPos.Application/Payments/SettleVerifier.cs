using YuPos.Data.Repositories;
using YuPos.Domain.Entities;

namespace YuPos.Application.Payments;

/// <summary>一次"账实核对"的结果。</summary>
/// <param name="Ok">三者是否对得上</param>
/// <param name="Message">对不上时说明差在哪（直接给人看）</param>
public sealed record SettleCheck(bool Ok, string Message)
{
    public static SettleCheck Pass => new(true, string.Empty);
}

/// <summary>
/// 结账之后的**自校验**：订单、流水、金额三者必须对得上。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么"写进去了"还要再查一遍</b>：写库成功只说明 SQL 没报错，
/// 不说明写对了。真实会发生的错法至少有三种：
/// </para>
/// <list type="bullet">
///   <item>订单写成 PAID 但流水没落（事务边界被改动、以后有人加分支时最容易出）；</item>
///   <item>流水金额与 <c>paid_cent</c> 不一致（优惠/找零算错，营业额就会虚高或虚低）；</item>
///   <item>流水挂在别的订单上（<c>order_id</c> 传错，对账时两边都找不到）。</item>
/// </list>
/// <para>
/// 这三条都不会抛异常，只会安静地让账目错一辈子 —— 所以必须主动查。
/// 查出来不自动改（钱的事不许程序猜），只报给人。
/// </para>
/// </remarks>
public static class SettleVerifier
{
    /// <summary>
    /// 核对某个订单的结账结果。
    /// </summary>
    /// <param name="repos">仓储</param>
    /// <param name="orderId">订单 id</param>
    /// <param name="payNo">本次收款用的流水号</param>
    public static SettleCheck Verify(Repositories repos, long orderId, string payNo)
    {
        ArgumentNullException.ThrowIfNull(repos);

        var order = repos.Orders.GetByKey(orderId);

        if (order is null)
        {
            return new SettleCheck(false, $"订单 {orderId} 读不回来");
        }

        if (!string.Equals(order.Status, OrderStatus.Paid, StringComparison.Ordinal))
        {
            return new SettleCheck(false, $"订单状态是「{order.Status}」，不是已结账");
        }

        var pay = repos.PayTransactions.GetByPayNo(payNo);

        if (pay is null)
        {
            return new SettleCheck(false, $"这次收款没有留下流水（{payNo}）");
        }

        if (pay.OrderId != orderId)
        {
            return new SettleCheck(false, $"流水 {payNo} 挂在订单 {pay.OrderId} 上，不是这一单");
        }

        if (!string.Equals(pay.Status, PayStatus.Success, StringComparison.Ordinal))
        {
            return new SettleCheck(false, $"流水 {payNo} 的状态是「{pay.Status}」，不是成功");
        }

        if (pay.AmountCent != order.PaidCent)
        {
            return new SettleCheck(
                false,
                $"流水金额 {pay.AmountCent} 分与订单实收 {order.PaidCent} 分不一致");
        }

        return SettleCheck.Pass;
    }
}

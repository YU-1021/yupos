using YuPos.Domain.Entities;

namespace YuPos.Application.Printing;

/// <summary>
/// "这张工单能不能补打"的**唯一规则来源**。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要单独抽出来</b>：这条规则原来只装在队列页那一层
/// （<c>PrintQueueService.Reprint</c>），而首页"待补打"卡片直接调
/// <c>PrintService.ReprintTicket</c>，绕过了它。于是同一张单：
/// 队列页说"不许重打"，首页双击却能再打一遍 —— <b>后厨多做一份菜</b>，
/// 而代码注释里明明写着"重打会让后厨再做一份，所以不提供重打"。
/// </para>
/// <para>
/// 规则收在这里之后，服务层（最后一道）、队列页（提前置灰）、首页（同一入口）
/// 用的是同一份判断，不存在"按钮灰了但快捷键还能绕过"。
/// </para>
/// </remarks>
public static class TicketReprintPolicy
{
    /// <summary>
    /// 为什么这张不能补打；可以补打就返回 null。
    /// </summary>
    /// <remarks>
    /// 只有<b>明确没打出来</b>的单才允许补打：
    /// 打失败的（<c>FAIL</c>）和"提交了但没确认"的（<c>UNCONFIRMED</c>）。
    /// 其余一律拒绝并说明理由 —— 尤其是 <c>SUCCESS</c>，重打等于让厨房再做一份。
    /// </remarks>
    public static string? BlockedReason(PrintTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);

        return ticket.Status switch
        {
            TicketStatus.Success =>
                "这张已经打成功了。重打会让后厨再做一份（重复出菜），所以不提供重打。",

            TicketStatus.Pending =>
                "这张还没有打印结果，可能正在打，先不要重打。",

            TicketStatus.Voided =>
                "这张已经标记为「不再打」。",

            _ => null
        };
    }
}

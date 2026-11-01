using YuPos.Data.Repositories;
using YuPos.Domain.Entities;

namespace YuPos.Application.Orders;

/// <summary>
/// 订单查询条件（订单管理页）。
/// </summary>
/// <param name="From">起始营业日（含当天）</param>
/// <param name="To">结束营业日（含当天）</param>
/// <param name="Status">状态；null 或 "ALL" 表示不限</param>
/// <param name="Keyword">订单号 / 桌号 模糊匹配</param>
/// <param name="Page">页码，从 1 开始</param>
/// <param name="PageSize">每页条数</param>
public sealed record OrderQuery(
    DateOnly From,
    DateOnly To,
    string? Status = null,
    string? Keyword = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>
/// 订单查询结果：当前页的行 + **整个筛选范围**的汇总。
/// </summary>
/// <remarks>
/// 行与汇总是两个来源（<c>LIMIT/OFFSET</c> 与 <c>COUNT/SUM</c>），
/// 但它们必须用<b>同一套筛选条件</b>，否则会出现"列表 3 条、汇总说 5 条"这种
/// 让人不敢对账的情况。所以两者在这里一起返回，由 <c>OrderService.Query</c> 保证同源。
/// </remarks>
/// <param name="Rows">当前页的订单（新的在前）</param>
/// <param name="Totals">全范围汇总</param>
/// <param name="Page">实际页码（超范围时会被夹到最后一页）</param>
/// <param name="PageSize">每页条数</param>
public sealed record OrderQueryResult(
    IReadOnlyList<Order> Rows,
    OrderTotals Totals,
    int Page,
    int PageSize)
{
    /// <summary>总页数（至少 1 —— 空结果也该显示"第 1 / 1 页"，而不是"第 1 / 0 页"）</summary>
    public int PageCount => (int)Math.Max(1, (Totals.OrderCount + PageSize - 1) / PageSize);

    public bool HasPrevious => Page > 1;

    public bool HasNext => Page < PageCount;

    /// <summary>页码文案：<c>第 2 / 5 页（共 213 单）</c></summary>
    public string PageText => $"第 {Page} / {PageCount} 页（共 {Totals.OrderCount} 单）";
}

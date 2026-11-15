using YuPos.Application.Orders;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 订单管理页的查询（<see cref="OrderService.Query"/>）。
/// </summary>
/// <remarks>
/// 重点在两个容易出错、出错又不容易发现的地方：
/// <list type="number">
///   <item><b>日期边界</b>：区间是"含当天整天"的。写成不含当天，
///     当天开的单会看不见 —— 而收银员查的正是今天。</item>
///   <item><b>汇总口径</b>：汇总必须是<b>整个筛选范围</b>的，不是当前页的。
///     按页算的话翻到第 2 页金额就变了，对账时会被误导。</item>
/// </list>
/// </remarks>
public class OrderQueryTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public OrderQueryTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    /// <summary>在某一天开一张单，返回订单</summary>
    private Order Open(DateTime at, string? tableNo = "6")
    {
        _db.Now = at;

        var cart = _db.CartWithStandardDish();
        cart.SetTable(tableNo);
        cart.SetPeopleCount(2);

        return _db.Orders.CreateOrder(cart, _db.OperatorId);
    }

    private static DateOnly Day(DateTime at) => DateOnly.FromDateTime(at);

    [Fact]
    public void 区间含当天整天()
    {
        var at = new DateTime(2026, 10, 31, 23, 30, 0);   // 当天最后一小时
        var order = Open(at);

        // 只查这一天：必须能查到 —— 区间是整天，不是"到零点为止"
        var sameDay = _db.Orders.Query(new OrderQuery(Day(at), Day(at)));
        Assert.Contains(sameDay.Rows, o => o.Id == order.Id);

        // 前一天：查不到
        var dayBefore = _db.Orders.Query(new OrderQuery(Day(at).AddDays(-1), Day(at).AddDays(-1)));
        Assert.Empty(dayBefore.Rows);

        // 后一天：查不到
        var dayAfter = _db.Orders.Query(new OrderQuery(Day(at).AddDays(1), Day(at).AddDays(1)));
        Assert.Empty(dayAfter.Rows);
    }

    [Fact]
    public void 区间首尾两端都包含()
    {
        // 营业日从 05:00 开始（见 BizCalendar）：首端要用 05:00 而不是 00:00
        var first = Open(new DateTime(2026, 10, 1, 5, 0, 0));
        var middle = Open(new DateTime(2026, 10, 15, 12, 0, 0));
        var last = Open(new DateTime(2026, 10, 31, 23, 59, 59));

        var result = _db.Orders.Query(new OrderQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        Assert.Equal(3, result.Totals.OrderCount);
        Assert.Contains(result.Rows, o => o.Id == first.Id);
        Assert.Contains(result.Rows, o => o.Id == middle.Id);
        Assert.Contains(result.Rows, o => o.Id == last.Id);
    }

    /// <summary>
    /// **凌晨 5 点前的单算前一天**（营业日口径）。
    /// </summary>
    /// <remarks>
    /// 大排档的夜宵做到一两点。按自然日分，01:30 那一桌会被算进"第二天"——
    /// 凌晨结账时看到的营业额只有那一桌；单号也会在 0 点突然从 0001 重来。
    /// 反向验证点：把 <c>OrderService.Query</c> 的区间改回按 "yyyy-MM-dd" 拼，
    /// 下面"凌晨单在 09-30 里查得到"这条必红。
    /// </remarks>
    [Fact]
    public void 凌晨五点的单算前一天()
    {
        var night = Open(new DateTime(2026, 10, 1, 1, 30, 0));   // 10-01 凌晨 1:30
        var morning = Open(new DateTime(2026, 10, 1, 5, 0, 0));  // 10-01 早 5:00

        // 10-01 凌晨那单属于 09-30 这个营业日
        var prev = _db.Orders.Query(new OrderQuery(new DateOnly(2026, 9, 30), new DateOnly(2026, 9, 30)));
        Assert.Contains(prev.Rows, o => o.Id == night.Id);
        Assert.DoesNotContain(prev.Rows, o => o.Id == morning.Id);

        // 10-01 这个营业日从 05:00 起，只有 morning
        var today = _db.Orders.Query(new OrderQuery(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1)));
        Assert.Contains(today.Rows, o => o.Id == morning.Id);
        Assert.DoesNotContain(today.Rows, o => o.Id == night.Id);
    }

    /// <summary>单号里的日期也用营业日：凌晨开的单跟"当天晚饭那批"同一日期段。</summary>
    [Fact]
    public void 凌晨开的单号用前一天的日期()
    {
        _db.Now = new DateTime(2026, 10, 1, 1, 30, 0);

        var cart = _db.CartWithStandardDish();
        cart.SetTable("6");
        cart.SetPeopleCount(2);

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        Assert.Contains("20260930", order.OrderNo, StringComparison.Ordinal);
    }

    [Fact]
    public void 按状态过滤()
    {
        var paid = Open(new DateTime(2026, 10, 31, 12, 0, 0));
        var pending = Open(new DateTime(2026, 10, 31, 13, 0, 0));

        _db.Orders.CheckoutCash(paid.Id, _db.OperatorId);

        var day = new DateOnly(2026, 10, 31);

        Assert.Equal(2, _db.Orders.Query(new OrderQuery(day, day)).Totals.OrderCount);
        Assert.Equal(1, _db.Orders.Query(new OrderQuery(day, day, OrderStatus.Paid)).Totals.OrderCount);
        Assert.Equal(1, _db.Orders.Query(new OrderQuery(day, day, OrderStatus.Pending)).Totals.OrderCount);

        var paidOnly = _db.Orders.Query(new OrderQuery(day, day, OrderStatus.Paid));
        Assert.Equal(paid.Id, Assert.Single(paidOnly.Rows).Id);

        Assert.Empty(_db.Orders.Query(new OrderQuery(day, day, OrderStatus.Cancelled)).Rows);
    }

    [Fact]
    public void 状态不限时用null或ALL都行()
    {
        Open(new DateTime(2026, 10, 31, 12, 0, 0));
        var day = new DateOnly(2026, 10, 31);

        Assert.Equal(1, _db.Orders.Query(new OrderQuery(day, day, Status: null)).Totals.OrderCount);
        Assert.Equal(1, _db.Orders.Query(new OrderQuery(day, day, Status: "ALL")).Totals.OrderCount);
    }

    [Fact]
    public void 关键字匹配单号与桌号()
    {
        var six = Open(new DateTime(2026, 10, 31, 12, 0, 0), tableNo: "6");
        var eight = Open(new DateTime(2026, 10, 31, 13, 0, 0), tableNo: "8");
        var day = new DateOnly(2026, 10, 31);

        // 桌号
        var byTable = _db.Orders.Query(new OrderQuery(day, day, Keyword: "8"));
        Assert.Equal(eight.Id, Assert.Single(byTable.Rows).Id);

        // 单号（片段）
        var byNo = _db.Orders.Query(new OrderQuery(day, day, Keyword: six.OrderNo));
        Assert.Equal(six.Id, Assert.Single(byNo.Rows).Id);

        // 查不到
        Assert.Empty(_db.Orders.Query(new OrderQuery(day, day, Keyword: "不存在的关键字")).Rows);
    }

    [Fact]
    public void 打包单也能按关键字找到桌号列不炸()
    {
        // 打包单没有桌号（table_no 为 NULL）；筛选里用 IFNULL 兜住，
        // 否则 LIKE 遇到 NULL 会让整条记录消失
        var takeaway = Open(new DateTime(2026, 10, 31, 12, 0, 0), tableNo: null);
        var day = new DateOnly(2026, 10, 31);

        var all = _db.Orders.Query(new OrderQuery(day, day));
        Assert.Equal(takeaway.Id, Assert.Single(all.Rows).Id);

        // 按单号仍能查到打包单
        var byNo = _db.Orders.Query(new OrderQuery(day, day, Keyword: takeaway.OrderNo));
        Assert.Equal(takeaway.Id, Assert.Single(byNo.Rows).Id);
    }

    /// <summary>
    /// **汇总按整个范围算，不是按当前页** —— 这是这一页最容易骗人的地方。
    /// </summary>
    [Fact]
    public void 汇总按整个范围算而不是当前页()
    {
        for (var i = 0; i < 5; i++)
        {
            var order = Open(new DateTime(2026, 10, 31, 12 + i, 0, 0));
            _db.Orders.CheckoutCash(order.Id, _db.OperatorId);
        }

        var day = new DateOnly(2026, 10, 31);
        var pageSize = 2;

        var page1 = _db.Orders.Query(new OrderQuery(day, day, Page: 1, PageSize: pageSize));

        // 第 1 页只有 2 行，但汇总说的是 5 单
        Assert.Equal(2, page1.Rows.Count);
        Assert.Equal(5, page1.Totals.OrderCount);
        Assert.Equal(3, page1.PageCount);
        Assert.True(page1.HasNext);
        Assert.False(page1.HasPrevious);

        // 翻到第 2、3 页，汇总必须一模一样
        var page2 = _db.Orders.Query(new OrderQuery(day, day, Page: 2, PageSize: pageSize));
        var page3 = _db.Orders.Query(new OrderQuery(day, day, Page: 3, PageSize: pageSize));

        Assert.Equal(page1.Totals, page2.Totals);
        Assert.Equal(page1.Totals, page3.Totals);

        Assert.True(page2.HasPrevious);
        Assert.True(page2.HasNext);
        Assert.Single(page3.Rows);   // 5 单、每页 2 → 第 3 页剩 1 单
        Assert.False(page3.HasNext);
    }

    [Fact]
    public void 分页不重不漏()
    {
        var ids = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(Open(new DateTime(2026, 10, 31, 12 + i, 0, 0)).Id);
        }

        var day = new DateOnly(2026, 10, 31);
        var seen = new List<long>();

        for (var page = 1; page <= 3; page++)
        {
            seen.AddRange(_db.Orders.Query(new OrderQuery(day, day, Page: page, PageSize: 2))
                .Rows.Select(o => o.Id));
        }

        Assert.Equal(ids.Count, seen.Count);
        Assert.Equal(ids.OrderBy(x => x), seen.OrderBy(x => x));
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }

    [Fact]
    public void 新的排在前面()
    {
        var older = Open(new DateTime(2026, 10, 31, 12, 0, 0));
        var newer = Open(new DateTime(2026, 10, 31, 13, 0, 0));

        var day = new DateOnly(2026, 10, 31);
        var rows = _db.Orders.Query(new OrderQuery(day, day)).Rows;

        Assert.Equal(newer.Id, rows[0].Id);
        Assert.Equal(older.Id, rows[1].Id);
    }

    /// <summary>
    /// 页码超范围时**夹到最后一页**，不是返回空。
    /// </summary>
    /// <remarks>
    /// 场景："查到第 3 页，然后删掉几条，再点下一页" ——
    /// 返回空会让人以为数据全没了。
    /// </remarks>
    [Fact]
    public void 页码超范围夹到最后一页()
    {
        Open(new DateTime(2026, 10, 31, 12, 0, 0));
        Open(new DateTime(2026, 10, 31, 13, 0, 0));

        var day = new DateOnly(2026, 10, 31);
        var result = _db.Orders.Query(new OrderQuery(day, day, Page: 99, PageSize: 1));

        Assert.Equal(2, result.Page);            // 夹到最后一页
        Assert.Single(result.Rows);
        Assert.False(result.HasNext);
        Assert.True(result.HasPrevious);
    }

    [Fact]
    public void 页码小于1也夹到第一页()
    {
        Open(new DateTime(2026, 10, 31, 12, 0, 0));

        var day = new DateOnly(2026, 10, 31);
        var result = _db.Orders.Query(new OrderQuery(day, day, Page: 0, PageSize: 10));

        Assert.Equal(1, result.Page);
        Assert.Single(result.Rows);
    }

    [Fact]
    public void 空结果也是第一页而不是第零页()
    {
        var day = new DateOnly(2026, 10, 31);
        var result = _db.Orders.Query(new OrderQuery(day, day));

        Assert.Empty(result.Rows);
        Assert.Equal(0, result.Totals.OrderCount);

        // "第 1 / 1 页" —— 显示"第 1 / 0 页"会像是坏了
        Assert.Equal(1, result.PageCount);
        Assert.Equal(1, result.Page);
        Assert.Equal("第 1 / 1 页（共 0 单）", result.PageText);
    }

    [Fact]
    public void 每页条数会被夹到合理范围()
    {
        Open(new DateTime(2026, 10, 31, 12, 0, 0));
        var day = new DateOnly(2026, 10, 31);

        Assert.Equal(1, _db.Orders.Query(new OrderQuery(day, day, PageSize: 0)).PageSize);
        Assert.Equal(500, _db.Orders.Query(new OrderQuery(day, day, PageSize: 100000)).PageSize);
    }

    [Fact]
    public void 已作废的单计入作废数()
    {
        var order = Open(new DateTime(2026, 10, 31, 12, 0, 0));
        _db.Orders.Cancel(order.Id, "客人走了", _db.OperatorId);

        var day = new DateOnly(2026, 10, 31);
        var result = _db.Orders.Query(new OrderQuery(day, day));

        Assert.Equal(1, result.Totals.CancelledCount);
        Assert.Equal(0, result.Totals.PaidCent);
        Assert.Equal(1, result.Totals.OrderCount);
    }

    /// <summary>
    /// **起止日期反了 → 自动对调**，不是返回空。
    /// </summary>
    /// <remarks>
    /// 静默返回空最坑人：会以为"这天真的一单都没有"。
    /// （界面里也对调了，但守卫放在服务层才管得住所有调用方。）
    /// </remarks>
    [Fact]
    public void 起止日期反了会自动对调()
    {
        var order = Open(new DateTime(2026, 10, 15, 12, 0, 0));

        // 故意把起止写反
        var result = _db.Orders.Query(new OrderQuery(new DateOnly(2026, 10, 31), new DateOnly(2026, 10, 1)));

        Assert.Equal(order.Id, Assert.Single(result.Rows).Id);
        Assert.Equal(1, result.Totals.OrderCount);
    }

    /// <summary>
    /// **不认识的状态值 → 明确报错**，不是静默返回空。
    /// </summary>
    /// <remarks>
    /// 返回空会被误读成"没有单"；而这其实是程序把状态值写错了，应该当场说出来。
    /// </remarks>
    [Fact]
    public void 不认识的状态会明确报错()
    {
        var day = new DateOnly(2026, 10, 31);

        var ex = Assert.Throws<YuPos.Domain.DomainValidationException>(
            () => _db.Orders.Query(new OrderQuery(day, day, Status: "已付款")));

        Assert.Contains("已付款", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 已收金额只算真正收到钱的单()
    {
        var paid = Open(new DateTime(2026, 10, 31, 12, 0, 0));
        Open(new DateTime(2026, 10, 31, 13, 0, 0));   // 挂着没结

        var paidOrder = _db.Orders.CheckoutCash(paid.Id, _db.OperatorId);

        var day = new DateOnly(2026, 10, 31);
        var result = _db.Orders.Query(new OrderQuery(day, day));

        Assert.Equal(2, result.Totals.OrderCount);
        Assert.Equal(paidOrder.PaidCent, result.Totals.PaidCent);
        Assert.Equal(1, result.Totals.PendingCount);
    }
}

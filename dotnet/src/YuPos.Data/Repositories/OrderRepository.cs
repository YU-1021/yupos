using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 订单仓储。除通用增删改查外，提供订单管理页与营业汇总需要的查询。
/// </summary>
public sealed class OrderRepository : SqliteRepository<Order>
{
    public OrderRepository(SqliteConnection connection)
        : base(connection, Tables.Order.Table, Tables.Order.KeyColumn)
    {
    }

    /// <summary>
    /// 按日期区间 + 状态查询（订单管理页的主查询）。
    /// </summary>
    /// <param name="dateFrom">起始营业日 <c>yyyy-MM-dd</c>，含当天</param>
    /// <param name="dateTo">结束营业日 <c>yyyy-MM-dd</c>，含当天</param>
    /// <param name="status">状态；null 或 "ALL" 表示不限</param>
    /// <param name="keyword">订单号 / 桌号 模糊匹配</param>
    /// <param name="limit">本页条数</param>
    /// <param name="offset">偏移量</param>
    public IReadOnlyList<Order> List(
        string dateFrom,
        string dateTo,
        string? status = null,
        string? keyword = null,
        int limit = 50,
        int offset = 0)
    {
        var (where, parameters) = BuildFilter(dateFrom, dateTo, status, keyword);
        parameters.Add(("$limit", limit));
        parameters.Add(("$offset", offset));

        return Query(
            $"""
             SELECT * FROM "order"
             {where}
             ORDER BY id DESC
             LIMIT $limit OFFSET $offset;
             """,
            [.. parameters]);
    }

    /// <summary>
    /// 按同一筛选条件统计（**整个范围**，不是当前页）。
    /// </summary>
    /// <remarks>
    /// 统计口径必须是全范围：若按当前页算，翻到第 2 页金额就变了，对账时会被误导。
    /// </remarks>
    public OrderTotals Totals(
        string dateFrom,
        string dateTo,
        string? status = null,
        string? keyword = null)
    {
        var (where, parameters) = BuildFilter(dateFrom, dateTo, status, keyword);

        using var command = Connection.CreateCommand();
        command.CommandText =
            $"""
             SELECT COUNT(*)                                                    AS order_count,
                    IFNULL(SUM(CASE WHEN status IN ('PAID','MAKING','DONE')
                                    THEN paid_cent ELSE 0 END), 0)                  AS paid_cent,
                    -- **让价合计**：只有真收过钱的单才可能有让价
                    IFNULL(SUM(CASE WHEN status IN ('PAID','MAKING','DONE')
                                    THEN discount_cent ELSE 0 END), 0)              AS discount_cent,
                    -- **作废单不算应收**：它根本没发生过。
                    -- 原来这里 SUM(total_cent) 不过滤，于是"一张 100 元作废 + 一张 80 元已付"
                    -- 会显示"应收 180、实收 80"，差额看着像短款，其实只是自己作废掉的单。
                    IFNULL(SUM(CASE WHEN status <> 'CANCELLED'
                                    THEN total_cent ELSE 0 END), 0)                 AS total_cent,
                    IFNULL(SUM(CASE WHEN status = 'PENDING'   THEN 1 ELSE 0 END), 0) AS pending_count,
                    IFNULL(SUM(CASE WHEN status = 'CANCELLED' THEN 1 ELSE 0 END), 0) AS cancelled_count
             FROM "order"
             {where};
             """;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return new OrderTotals(0, 0, 0, 0, 0, 0);
        }

        return new OrderTotals(
            ReadInt64(reader, "order_count"),
            ReadInt64(reader, "paid_cent"),
            ReadInt64(reader, "total_cent"),
            ReadInt64(reader, "pending_count"),
            ReadInt64(reader, "cancelled_count"),
            ReadInt64(reader, "discount_cent"));
    }

    /// <summary>未结账的订单（收银台左侧列表用）</summary>
    public IReadOnlyList<Order> ListPending(string? tableNo = null, int limit = 200) =>
        tableNo is null
            ? Query(
                """
                SELECT * FROM "order" WHERE status = 'PENDING' ORDER BY id DESC LIMIT $limit;
                """,
                ("$limit", limit))
            : Query(
                """
                SELECT * FROM "order"
                 WHERE status = 'PENDING' AND table_no = $table
                 ORDER BY id DESC LIMIT $limit;
                """,
                ("$table", tableNo),
                ("$limit", limit));

    /// <summary>
    /// 补上时间部分：<b>已经是完整时间戳的原样放过</b>。
    /// </summary>
    /// <remarks>
    /// 营业日区间是 <c>[当天 05:00, 次日 04:59:59]</c>（见 <c>BizCalendar</c>），
    /// 调用方会把完整时间戳传进来。无脑再拼一个 " 00:00:00" 会得到
    /// <c>"2026-10-01 05:00:00 00:00:00"</c>，一条都查不到 —— 而界面显示"这天没有单"，
    /// 收银员会以为账丢了。
    /// </remarks>
    private static string WithTime(string dateOrTimestamp, string timeOfDay) =>
        dateOrTimestamp.Contains(' ', StringComparison.Ordinal)
            ? dateOrTimestamp
            : $"{dateOrTimestamp} {timeOfDay}";

    /// <summary>按单号取订单（单号唯一，且同时是微信 out_trade_no）</summary>
    public Order? GetByOrderNo(string orderNo)
    {
        var rows = Query(
            """
            SELECT * FROM "order" WHERE order_no = $orderNo LIMIT 1;
            """,
            ("$orderNo", orderNo));
        return rows.Count > 0 ? rows[0] : null;
    }

    /// <summary>
    /// 构建筛选条件。日期用字符串比较即可 ——
    /// 时间统一存成本地时间文本，按日期区间做字符串比较天然正确，且能走索引。
    /// </summary>
    private static (string Where, List<(string Name, object? Value)> Parameters) BuildFilter(
        string dateFrom,
        string dateTo,
        string? status,
        string? keyword)
    {
        var clauses = new List<string>();
        var parameters = new List<(string, object?)>();

        if (!string.IsNullOrWhiteSpace(dateFrom))
        {
            clauses.Add("created_at >= $from");
            parameters.Add(("$from", WithTime(dateFrom, "00:00:00")));
        }

        if (!string.IsNullOrWhiteSpace(dateTo))
        {
            clauses.Add("created_at <= $to");
            parameters.Add(("$to", WithTime(dateTo, "23:59:59")));
        }

        if (!string.IsNullOrWhiteSpace(status) &&
            !string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            clauses.Add("status = $status");
            parameters.Add(("$status", status));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            clauses.Add("(order_no LIKE $kw OR IFNULL(table_no, '') LIKE $kw)");
            parameters.Add(("$kw", $"%{keyword}%"));
        }

        var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : string.Empty;
        return (where, parameters);
    }

    private static long ReadInt64(Microsoft.Data.Sqlite.SqliteDataReader reader, string column) =>
        reader.IsDBNull(reader.GetOrdinal(column))
            ? 0
            : System.Convert.ToInt64(
                reader.GetValue(reader.GetOrdinal(column)),
                System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>订单汇总（整个筛选范围的口径）。</summary>
/// <param name="OrderCount">订单数</param>
/// <param name="PaidCent">已收合计（分）</param>
/// <param name="TotalCent">订单金额合计（分）</param>
/// <param name="PendingCount">待支付单数</param>
/// <param name="CancelledCount">已作废单数</param>
/// <param name="DiscountCent">让价合计（分），只算已收款的单</param>
public readonly record struct OrderTotals(
    long OrderCount,
    long PaidCent,
    long TotalCent,
    long PendingCount,
    long CancelledCount,
    long DiscountCent = 0);

using Microsoft.Data.Sqlite;

namespace YuPos.Data.Repositories;

/// <summary>
/// 一张"账实不符"的已结账订单。
/// </summary>
/// <param name="OrderId">订单 id</param>
/// <param name="OrderNo">单号</param>
/// <param name="TableNo">桌号（可能为空）</param>
/// <param name="PaidCent">订单记的实收</param>
/// <param name="SuccessCent">成功流水合计</param>
/// <param name="SuccessCount">成功流水条数</param>
public sealed record PaymentMismatch(
    long OrderId,
    string OrderNo,
    string? TableNo,
    long PaidCent,
    long SuccessCent,
    long SuccessCount);

/// <summary>
/// 对账用的专用查询。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么单独写一个仓储</b>：对账要的是"订单与流水<u>合起来</u>看"，
/// 通用仓储一次只能读一张表。用它逐单去查流水会变成 2000 次查询，
/// 自检面板每次刷新都要跑一遍——太重了。
/// </para>
/// <para>
/// 这里用<b>一条带 GROUP BY 的 SQL</b>直接算出"哪些已结账的订单对不上流水"：
/// 没有成功流水，或成功流水金额与 <c>paid_cent</c> 不一致。
/// </para>
/// </remarks>
public sealed class ReconciliationRepository
{
    private readonly SqliteConnection _connection;

    public ReconciliationRepository(SqliteConnection connection) =>
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <summary>
    /// 找出账实不符的已结账订单。
    /// </summary>
    /// <param name="fromText">起始时间（含），<c>yyyy-MM-dd HH:mm:ss</c></param>
    /// <param name="toText">结束时间（含）</param>
    /// <param name="limit">最多返回多少条（对账只为提醒，不需要全量）</param>
    public IReadOnlyList<PaymentMismatch> ListPaymentMismatches(
        string fromText,
        string toText,
        int limit = 200)
    {
        using var command = _connection.CreateCommand();
        command.CommandText =
            """
            SELECT o.id                                   AS order_id,
                   o.order_no                             AS order_no,
                   o.table_no                             AS table_no,
                   o.paid_cent                            AS paid_cent,
                   IFNULL(SUM(CASE WHEN p.status = 'SUCCESS' THEN p.amount_cent ELSE 0 END), 0) AS ok_cent,
                   SUM(CASE WHEN p.status = 'SUCCESS' THEN 1 ELSE 0 END)                        AS ok_count
              FROM "order" o
              LEFT JOIN "pay_transaction" p ON p.order_id = o.id
             WHERE o.status = 'PAID'
               AND o.created_at >= $from
               AND o.created_at <= $to
             GROUP BY o.id
            HAVING ok_count = 0 OR ok_cent <> o.paid_cent
             ORDER BY o.id DESC
             LIMIT $limit;
            """;

        command.Parameters.AddWithValue("$from", fromText);
        command.Parameters.AddWithValue("$to", toText);
        command.Parameters.AddWithValue("$limit", limit);

        var rows = new List<PaymentMismatch>();

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new PaymentMismatch(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5)));
        }

        return rows;
    }

    /// <summary>
    /// 有多少张已结账订单对不上流水（自检面板只要个数时用，不拉明细）。
    /// </summary>
    public long CountPaymentMismatches(string fromText, string toText) =>
        Convert.ToInt64(
            Scalar(
                """
                SELECT COUNT(*) FROM (
                    SELECT o.id
                      FROM "order" o
                      LEFT JOIN "pay_transaction" p ON p.order_id = o.id
                     WHERE o.status = 'PAID'
                       AND o.created_at >= $from
                       AND o.created_at <= $to
                     GROUP BY o.id
                    HAVING SUM(CASE WHEN p.status = 'SUCCESS' THEN 1 ELSE 0 END) = 0
                        OR IFNULL(SUM(CASE WHEN p.status = 'SUCCESS' THEN p.amount_cent ELSE 0 END), 0) <> o.paid_cent
                );
                """,
                c =>
                {
                    c.Parameters.AddWithValue("$from", fromText);
                    c.Parameters.AddWithValue("$to", toText);
                }),
            System.Globalization.CultureInfo.InvariantCulture);

    private object? Scalar(string sql, Action<SqliteCommand>? bind)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);

        return command.ExecuteScalar();
    }
}

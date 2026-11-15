using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 支付流水仓储。除通用增删改查外，提供"按本地流水号点查"与"状态不明清单"。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么按 <c>pay_no</c> 点查而不是扫全表</b>：流水一年十万行，
/// 而 <c>pay_no</c> 上有 UNIQUE 约束（SQLite 自动建索引），点查是 O(log n)。
/// 收款路径上每一次扫全表都要分配十万个对象 + GC，收银台会偶发卡顿。
/// </para>
/// </remarks>
public sealed class PayTransactionRepository : SqliteRepository<PayTransaction>
{
    public PayTransactionRepository(SqliteConnection connection)
        : base(connection, Tables.PayTransaction.Table, Tables.PayTransaction.KeyColumn)
    {
    }

    /// <summary>按本地流水号（唯一）取一条；没有返回 null</summary>
    public PayTransaction? GetByPayNo(string payNo)
    {
        if (string.IsNullOrWhiteSpace(payNo))
        {
            return null;
        }

        return Query("SELECT * FROM \"pay_transaction\" WHERE pay_no = $no LIMIT 1;", ("$no", payNo))
            .FirstOrDefault();
    }

    /// <summary>某个订单下所有流水（对账要看"这一单到底问过微信几次钱"）</summary>
    public IReadOnlyList<PayTransaction> ListByOrder(long orderId) =>
        Query(
            "SELECT * FROM \"pay_transaction\" WHERE order_id = $id ORDER BY id;",
            ("$id", orderId));

    /// <summary>
    /// "结果不明"的流水（<c>WAITING</c> / <c>TIMEOUT</c>）：<b>必须人工到微信后台核对</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这正是"写前意图"的用处：在调微信<b>之前</b>先落一条 <c>WAITING</c>，
    /// 断电、崩溃、拔网线都会留下这一行 —— 重启后就能看见"有一笔钱不知道收没收到"。
    /// 没有这一行的年代，那种情况库里干干净净，谁也不知道发生过。
    /// </para>
    /// <para>
    /// <c>INIT</c> 一并算进来：它是更早版本写下的"要收款"标记，同样没结论。
    /// </para>
    /// </remarks>
    /// <param name="createdFrom">
    /// 只要这个时间之后的（<c>yyyy-MM-dd HH:mm:ss</c>）。传空表示不限 ——
    /// 老账一般早就人工核对过了，默认只看最近的，免得首页永远挂着几年前的悬案。
    /// </param>
    public IReadOnlyList<PayTransaction> ListUnresolved(string? createdFrom = null) =>
        string.IsNullOrWhiteSpace(createdFrom)
            ? Query(
                """
                SELECT * FROM "pay_transaction"
                WHERE status IN ($init, $waiting, $timeout)
                ORDER BY id DESC;
                """,
                ("$init", PayStatus.Init),
                ("$waiting", PayStatus.Waiting),
                ("$timeout", PayStatus.Timeout))
            : Query(
                """
                SELECT * FROM "pay_transaction"
                WHERE status IN ($init, $waiting, $timeout)
                  AND created_at >= $from
                ORDER BY id DESC;
                """,
                ("$init", PayStatus.Init),
                ("$waiting", PayStatus.Waiting),
                ("$timeout", PayStatus.Timeout),
                ("$from", createdFrom));
}

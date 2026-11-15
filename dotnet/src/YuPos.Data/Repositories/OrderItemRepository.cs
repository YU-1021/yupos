using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 订单明细仓储。
/// </summary>
/// <remarks>
/// <b>只做数据搬运，不含任何数量/金额计算。</b>
/// "有效数量 = 原数量 - 已退份数"、"加菜也能被退"这些规则属于领域层（P2），
/// 放在仓储里会导致换个调用方就算错。
/// </remarks>
public sealed class OrderItemRepository : SqliteRepository<OrderItem>
{
    public OrderItemRepository(SqliteConnection connection)
        : base(connection, Tables.OrderItem.Table, Tables.OrderItem.KeyColumn)
    {
    }

    /// <summary>某张单的全部明细，按 <c>id</c> 升序（= 录入顺序）</summary>
    public IReadOnlyList<OrderItem> ListByOrder(long orderId) =>
        Query(
            """
            SELECT * FROM order_item WHERE order_id = $orderId ORDER BY id ASC;
            """,
            ("$orderId", orderId));

    /// <summary>某张单里指定类型的明细（如只看 ADD 加菜行）</summary>
    public IReadOnlyList<OrderItem> ListByOrderAndType(long orderId, string changeType) =>
        Query(
            """
            SELECT * FROM order_item
             WHERE order_id = $orderId AND change_type = $changeType
             ORDER BY id ASC;
            """,
            ("$orderId", orderId),
            ("$changeType", changeType));

    /// <summary>某张单的有效行（排除退菜留痕行）</summary>
    public IReadOnlyList<OrderItem> ListEffectiveByOrder(long orderId) =>
        Query(
            """
            SELECT * FROM order_item
             WHERE order_id = $orderId AND change_type <> 'VOID'
             ORDER BY id ASC;
            """,
            ("$orderId", orderId));

    /// <summary>
    /// 指向某行的退菜留痕行（用于算"这一行被退了几份"）。
    /// </summary>
    public IReadOnlyList<OrderItem> ListVoidsFor(long refItemId) =>
        Query(
            """
            SELECT * FROM order_item
             WHERE ref_item_id = $refId AND change_type = 'VOID'
             ORDER BY id ASC;
            """,
            ("$refId", refItemId));

    /// <summary>该单的明细数量（只读诊断用，避免把整表读进内存）</summary>
    public long CountByOrder(long orderId) =>
        System.Convert.ToInt64(
            Scalar(
                "SELECT COUNT(*) FROM order_item WHERE order_id = $orderId;",
                ("$orderId", orderId)) ?? 0L,
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 某道菜被卖过多少行（删菜前的守门用）。
    /// </summary>
    /// <remarks>
    /// 走 SQL 计数而不是把整张明细表读进内存：明细是订单里增长最快的一张表，
    /// 一年几十万行，菜单管理页点一下"删除"不该把整表拉起来。
    /// </remarks>
    public long CountByDish(long dishId) =>
        System.Convert.ToInt64(
            Scalar(
                "SELECT COUNT(*) FROM order_item WHERE dish_id = $dishId;",
                ("$dishId", dishId)) ?? 0L,
            System.Globalization.CultureInfo.InvariantCulture);
}

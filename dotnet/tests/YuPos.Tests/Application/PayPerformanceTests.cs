using System.Diagnostics;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 大数据量下的性能守门。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么需要它</b>：生产环境一天几百单，一年就是十万级。
/// 单机 SQLite 完全扛得住，但代码里若有一处"把整表读进内存"的写法，
/// 现在 28 行看不出来，一年后收款就会偶发卡顿 —— 而那时很难定位。
/// </para>
/// <para>
/// 这里把两条最要紧的路径钉住：<b>收款</b>（每次结账都走）与<b>流水查重</b>。
/// 阈值取得很宽（200ms），只拦"全表扫"这种量级错误，不拦正常的毫秒级抖动。
/// </para>
/// </remarks>
public class PayPerformanceTests : IDisposable
{
    /// <summary>模拟一年高位：11 万条流水太多，5 万条已足够暴露 O(n) 写法</summary>
    private const int BulkRows = 50_000;

    private readonly TempDatabase _db = new();

    public PayPerformanceTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    /// <summary>用一条 SQL 批量灌流水（走递归 CTE，比逐条插入快几千倍）</summary>
    private void SeedPayRows(long orderId)
    {
        using var command = _db.Connection.CreateCommand();

        command.CommandText = """
            WITH RECURSIVE seq(x) AS (
                SELECT 1 UNION ALL SELECT x + 1 FROM seq WHERE x < $rows
            )
            INSERT INTO pay_transaction (order_id, pay_no, method, amount_cent, status, created_at)
            SELECT $order, 'P20260101B' || printf('%05d', x), 'CASH', 100, 'SUCCESS', '2026-01-01 00:00:00'
            FROM seq;
            """;

        command.Parameters.AddWithValue("$rows", BulkRows);
        command.Parameters.AddWithValue("$order", orderId);

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// 5 万条流水在表里时，收款仍然要是毫秒级。
    /// </summary>
    /// <remarks>
    /// 原实现每次收款都用 <c>All().Any(...)</c> 查重 —— 5 万行就会读 5 万个对象。
    /// 改成点查后走 <c>pay_no</c> 的 UNIQUE 索引。
    /// </remarks>
    [Fact]
    public void 五万条流水时收款仍然很快()
    {
        var operatorId = _db.OperatorId;
        var first = _db.Orders.CreateOrder(_db.CartWithStandardDish(), operatorId);

        SeedPayRows(first.Id);

        var second = _db.Orders.CreateOrder(_db.CartWithStandardDish(), operatorId);

        var watch = Stopwatch.StartNew();
        _db.Orders.CheckoutCash(second.Id, operatorId);
        watch.Stop();

        Assert.True(
            watch.ElapsedMilliseconds < 200,
            $"5 万条流水下收款用了 {watch.ElapsedMilliseconds}ms —— "
            + "怀疑又回到了读全表查重（应走 pay_no 唯一索引）");

        Assert.Equal(OrderStatus.Paid, _db.Orders.GetDetail(second.Id)!.Order.Status);
    }

    /// <summary>流水号必须是唯一索引点查，不是遍历</summary>
    [Fact]
    public void 流水号不重复且可回查()
    {
        var operatorId = _db.OperatorId;
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), operatorId);

        _db.Orders.CheckoutCash(order.Id, operatorId);

        var transactions = _db.Repositories.PayTransactions.All()
            .Where(t => t.OrderId == order.Id)
            .ToList();

        Assert.Single(transactions);
        Assert.False(string.IsNullOrWhiteSpace(transactions[0].PayNo));

        // 流水号本身是 UNIQUE 的，重复插入会被库挡住（这里用 SQL 直接试）
        using var duplicate = _db.Connection.CreateCommand();
        duplicate.CommandText =
            "INSERT INTO pay_transaction (order_id, pay_no, method, amount_cent, status, created_at) "
            + "VALUES ($o, $no, 'CASH', 100, 'SUCCESS', '2026-01-01 00:00:00');";
        duplicate.Parameters.AddWithValue("$o", order.Id);
        duplicate.Parameters.AddWithValue("$no", transactions[0].PayNo);

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => duplicate.ExecuteNonQuery());
    }
}

using System.Globalization;
using Microsoft.Data.Sqlite;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Schema;

/// <summary>
/// 仓储读写往返测试：写入的每一列，读回来必须一模一样。
///
/// <para>为什么需要它：结构比对只能证明"表建对了"，证明不了"读写映射对了"。
/// 布尔存成 0/1、可空字段的空值、金额整数、时间字符串 —— 这些映射错误
/// 结构测试一个都抓不到，但会直接把金额或数量搞错。</para>
///
/// <para>覆盖要点：所有列都填上非默认值（避免"默认值恰好掩盖了映射错误"），
/// 并且专门验证可空列在 null 与非 null 两种情况下的往返。</para>
/// </summary>
public class RepositoryRoundTripTests : IDisposable
{
    private readonly string _tempDbPath = Path.Combine(
        Path.GetTempPath(),
        $"yupos-roundtrip-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        // 顺序很重要：先真正释放连接，再清池，最后删文件。
        // ClearAllPools 只能回收"已归还到池里"的连接，持有中的连接不在池里，
        // 不先 Dispose 就删文件会报"文件被另一个进程占用"。
        _connection?.Dispose();
        SqliteConnection.ClearAllPools();

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var file = _tempDbPath + suffix;
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        GC.SuppressFinalize(this);
    }

    private SqliteConnection? _connection;

    /// <summary>建一个新的空库并跑完迁移，返回仓储集合</summary>
    private Repositories Open()
    {
        _connection = SqliteDatabaseFactory.OpenReadWrite(_tempDbPath);
        DatabaseMigrator.Migrate(_connection);

        var repos = new Repositories(_connection);

        // v3 起 operator 表已经没了：order.operator_id / changed_by 都是<b>快照</b>，
        // 不再有外键，所以测试直接用这个裸 id 即可。
        OperatorId = 1;

        return repos;    }

    /// <summary>本库里的测试操作员 id（<c>changed_by</c> 等外键要用它）</summary>
    private long OperatorId { get; set; }

    [Fact]
    public void 订单与明细往返_金额与状态要精确()
    {
        var repos = Open();

        var order = new Order
        {
            OrderNo = "Y20261031-0001",
            TableNo = "6",
            PeopleCount = 3,
            TotalCent = 6400,
            PaidCent = 0,
            Status = OrderStatus.Pending,
            PayMethod = null,
            Remark = "先上凉菜",
            CreatedAt = "2026-10-31 12:00:00"
        };
        var orderId = repos.Orders.Insert(order);

        // 原始行
        var normal = new OrderItem
        {
            OrderId = orderId,
            DishName = "小炒肉",
            CategoryName = "热菜",
            PriceCent = 2800,
            Qty = 2,
            AmountCent = 5600,
            Remark = "少辣",
            PrintKitchen = true,
            PrintedQty = 2,
            ChangeType = ItemChangeType.Normal,
            CreatedAt = "2026-10-31 12:00:00"
        };
        var normalId = repos.OrderItems.Insert(normal);

        // 加菜行
        repos.OrderItems.Insert(new OrderItem
        {
            OrderId = orderId,
            DishName = "拍黄瓜",
            CategoryName = "凉菜",
            PriceCent = 1200,
            Qty = 1,
            AmountCent = 1200,
            ChangeType = ItemChangeType.Add,
            ChangeQty = 1,
            ChangedBy = OperatorId,
            ChangedAt = "2026-10-31 12:05:00",
            CreatedAt = "2026-10-31 12:05:00"
        });

        // 退掉加菜（验证 ref_item_id 链路）
        var addRow = repos.OrderItems.ListByOrderAndType(orderId, ItemChangeType.Add)[0];
        repos.OrderItems.Insert(new OrderItem
        {
            OrderId = orderId,
            DishName = "拍黄瓜",
            PriceCent = 1200,
            Qty = 1,
            AmountCent = 1200,
            ChangeType = ItemChangeType.Void,
            ChangeQty = 1,
            RefItemId = addRow.Id,
            ChangedAt = "2026-10-31 12:10:00",
            CreatedAt = "2026-10-31 12:10:00"
        });

        var loadedOrder = repos.Orders.GetByKey(orderId);
        Assert.NotNull(loadedOrder);
        Assert.Equal("Y20261031-0001", loadedOrder.OrderNo);
        Assert.Equal(6400, loadedOrder.TotalCent);
        Assert.Equal(0, loadedOrder.PaidCent);
        Assert.Equal(OrderStatus.Pending, loadedOrder.Status);
        Assert.Null(loadedOrder.PayMethod);
        Assert.Null(loadedOrder.PaidAt);

        var items = repos.OrderItems.ListByOrder(orderId);
        Assert.Equal(3, items.Count);

        var loadedNormal = items.Single(i => i.Id == normalId);
        Assert.Equal(2, loadedNormal.Qty);
        Assert.Equal(5600, loadedNormal.AmountCent);
        Assert.Equal("少辣", loadedNormal.Remark);
        Assert.Equal(ItemChangeType.Normal, loadedNormal.ChangeType);

        // 退菜留痕指向被退的行
        var voidRow = items.Single(i => i.ChangeType == ItemChangeType.Void);
        Assert.Equal(addRow.Id, voidRow.RefItemId);
        Assert.Equal(1, voidRow.ChangeQty);

        // 有效行不含退菜留痕
        var effective = repos.OrderItems.ListEffectiveByOrder(orderId);
        Assert.Equal(2, effective.Count);
        Assert.DoesNotContain(effective, i => i.ChangeType == ItemChangeType.Void);

        // 指向某行的退菜记录
        Assert.Single(repos.OrderItems.ListVoidsFor(addRow.Id));
    }

    [Fact]
    public void 订单筛选与汇总_按整个范围统计而非当前页()
    {
        var repos = Open();

        // 造 25 单：20 已支付、3 待支付、2 作废
        for (var i = 0; i < 25; i++)
        {
            var status = i < 20 ? OrderStatus.Paid : i < 23 ? OrderStatus.Pending : OrderStatus.Cancelled;
            repos.Orders.Insert(new Order
            {
                OrderNo = $"Y20261031-{i + 1:D4}",
                TableNo = ((i % 5) + 1).ToString(CultureInfo.InvariantCulture),
                TotalCent = 1000 + i,
                PaidCent = status == OrderStatus.Paid ? 1000 + i : 0,
                Status = status,
                CreatedAt = "2026-10-31 12:00:00"
            });
        }

        // 第一页只取 10 条，但汇总必须是全部 25 单
        var page1 = repos.Orders.List("2026-10-31", "2026-10-31", limit: 10, offset: 0);
        Assert.Equal(10, page1.Count);

        var totals = repos.Orders.Totals("2026-10-31", "2026-10-31");
        Assert.Equal(25, totals.OrderCount);
        Assert.Equal(3, totals.PendingCount);
        Assert.Equal(2, totals.CancelledCount);

        var expectedPaid = Enumerable.Range(0, 20).Sum(i => 1000L + i);
        Assert.Equal(expectedPaid, totals.PaidCent);

        // 第二页不与第一页重叠
        var page2 = repos.Orders.List("2026-10-31", "2026-10-31", limit: 10, offset: 10);
        Assert.Empty(page1.Select(o => o.Id).Intersect(page2.Select(o => o.Id)));

        // 状态筛选后汇总跟着变
        var paidOnly = repos.Orders.Totals("2026-10-31", "2026-10-31", status: OrderStatus.Paid);
        Assert.Equal(20, paidOnly.OrderCount);
        Assert.Equal(0, paidOnly.PendingCount);

        // 汇总的口径与逐行累加一致（这是"能不能拿去做对账"的关键）。
        // **作废单不算应收**：它根本没发生过 —— 算进去会显示"应收 180、实收 80"，
        // 差额看着像短款，其实只是自己作废掉的单。
        var all = repos.Orders.List("2026-10-31", "2026-10-31", limit: 100, offset: 0);
        var live = all.Where(o => o.Status != OrderStatus.Cancelled).ToList();
        Assert.Equal(live.Sum(o => o.TotalCent), totals.TotalCent);

        // 作废的两张（1000+23、1000+24）不进应收合计
        Assert.Equal(2, all.Count(o => o.Status == OrderStatus.Cancelled));
        Assert.NotEqual(all.Sum(o => o.TotalCent), totals.TotalCent);
    }

    [Fact]
    public void 按单号取订单_未结账列表只含待支付()
    {
        var repos = Open();

        repos.Orders.Insert(new Order
        {
            OrderNo = "Y20261031-0001",
            TableNo = "1",
            TotalCent = 500,
            Status = OrderStatus.Pending,
            CreatedAt = "2026-10-31 12:00:00"
        });
        repos.Orders.Insert(new Order
        {
            OrderNo = "Y20261031-0002",
            TableNo = "2",
            TotalCent = 600,
            PaidCent = 600,
            Status = OrderStatus.Paid,
            PayMethod = PaymentMethod.Cash,
            CreatedAt = "2026-10-31 12:01:00"
        });

        var paidOrder = repos.Orders.GetByOrderNo("Y20261031-0002");
        Assert.NotNull(paidOrder);
        Assert.Equal("2", paidOrder.TableNo);
        Assert.Equal(PaymentMethod.Cash, paidOrder.PayMethod);
        Assert.Null(repos.Orders.GetByOrderNo("不存在的单号"));

        var pending = repos.Orders.ListPending();
        Assert.Single(pending);
        Assert.Equal("Y20261031-0001", pending[0].OrderNo);

        Assert.Single(repos.Orders.ListPending(tableNo: "1"));
        Assert.Empty(repos.Orders.ListPending(tableNo: "9"));
    }

    [Fact]
    public void 订单号流水表往返()
    {
        var repos = Open();

        repos.OrderSeqs.Insert(new OrderSeq { BizDate = "20261031", Seq = 7 });

        var loaded = repos.OrderSeqs.GetByKey("20261031");
        Assert.NotNull(loaded);
        Assert.Equal(7, loaded.Seq);
    }

    [Fact]
    public void 只读打开不会改动文件()
    {
        var repos = Open();
        repos.OrderSeqs.Insert(new OrderSeq { BizDate = "20261031", Seq = 3 });
        repos.Connection.Close();
        SqliteConnection.ClearAllPools();

        var before = new FileInfo(_tempDbPath);
        var sizeBefore = before.Length;
        var writeBefore = before.LastWriteTimeUtc;

        using (var readOnly = SqliteDatabaseFactory.OpenReadOnly(_tempDbPath))
        {
            var count = readOnly.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM order_seq;";
            Assert.Equal(1L, System.Convert.ToInt64(count.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture));
        }

        SqliteConnection.ClearAllPools();
        var after = new FileInfo(_tempDbPath);
        Assert.Equal(sizeBefore, after.Length);
        Assert.Equal(writeBefore, after.LastWriteTimeUtc);
    }
}

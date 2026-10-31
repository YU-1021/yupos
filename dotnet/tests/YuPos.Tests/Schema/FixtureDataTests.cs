using Microsoft.Data.Sqlite;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Schema;

/// <summary>
/// 读**旧版程序生成的库**，核对数值是否正确。
///
/// <para>这是 P1 验收的替代方案：原计划用现场库夹具，但那需要用户从门店导出；
/// 在拿到之前，用 <c>scripts/make-db-fixture.mjs</c>（跑的是旧版 Node 代码）
/// 生成的合成库顶着 —— 它同样由**旧版实现**建表与写数据，
/// 所以"能不能正确读旧版写的库"这一点一样被验证到。</para>
///
/// <para>覆盖的边界都是踩过坑的：非厨房菜、临时菜品置顶、加菜被退（<c>ref_item_id</c>）、
/// 已作废单、历史支付方式。这些在结构比对里看不出来，只有读数据才验得到。</para>
///
/// <para>拿到现场库后，把它放到 <c>fixtures/production.db</c> 再补一组同口径的断言。</para>
/// </summary>
public class FixtureDataTests
{
    private const string FixtureFileName = "reference-v6.db";

    private static string FixturePath => Path.Combine(FixturePaths.FixturesDir, FixtureFileName);

    [Fact]
    public void 旧版生成的库能被打开且版本号为6()
    {
        Assert.True(File.Exists(FixturePath), $"夹具不存在：{FixturePath}。请先运行 node scripts/make-db-fixture.mjs");

        using var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath);
        Assert.Equal(6, DatabaseMigrator.GetSchemaVersion(connection));
    }

    [Fact]
    public void 基础资料的数量与字段都能正确读出()
    {
        using var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath);
        var repos = new Repositories(connection);

        Assert.Equal(3, repos.Categories.Count());
        Assert.Equal(3, repos.Dishes.Count());
        Assert.Equal(2, repos.Printers.Count());
        Assert.Equal(2, repos.Operators.Count());

        // 分类排序号：出菜单按它分组排序
        var hot = repos.Categories.All().Single(c => c.Name == "热菜");
        Assert.Equal(1, hot.SortNo);
        Assert.True(hot.IsEnabled);

        // 非厨房菜：print_kitchen = 0（酒水不送厨房，但出菜单仍要列）
        var beer = repos.Dishes.All().Single(d => d.Name == "冰镇啤酒");
        Assert.False(beer.PrintKitchen);
        Assert.Equal(600, beer.PriceCent);

        var lobster = repos.Dishes.All().Single(d => d.Name == "小炒肉");
        Assert.True(lobster.PrintKitchen);

        // 打印机：用途与纸宽
        var receipt = repos.Printers.All().Single(p => p.Usage == PrinterUsage.Receipt);
        Assert.True(receipt.IsDefault);
        Assert.Equal(32, receipt.PaperCols);
    }

    [Fact]
    public void 订单按日期区间查得到且汇总正确()
    {
        using var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath);
        var repos = new Repositories(connection);

        var orders = repos.Orders.List("2026-10-31", "2026-10-31", limit: 100, offset: 0);
        Assert.Equal(3, orders.Count);

        var totals = repos.Orders.Totals("2026-10-31", "2026-10-31");
        Assert.Equal(3, totals.OrderCount);
        // 只有订单 2 是已支付（现金 2800）
        Assert.Equal(2800, totals.PaidCent);
        Assert.Equal(6400 + 2800 + 1200, totals.TotalCent);
        Assert.Equal(1, totals.PendingCount);
        Assert.Equal(1, totals.CancelledCount);

        // 日期区间外查不到
        Assert.Empty(repos.Orders.List("2026-11-01", "2026-11-01", limit: 100, offset: 0));

        var paid = repos.Orders.List("2026-10-31", "2026-10-31", status: OrderStatus.Paid, limit: 100, offset: 0);
        Assert.Single(paid);
        Assert.Equal(PaymentMethod.Cash, paid[0].PayMethod);
        Assert.Equal("2026-10-31 12:30:00", paid[0].PaidAt);
    }

    [Fact]
    public void 明细的追加式留痕与边界都能正确读出()
    {
        using var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath);
        var repos = new Repositories(connection);

        var pendingOrder = repos.Orders.List("2026-10-31", "2026-10-31", status: OrderStatus.Pending, limit: 1, offset: 0)[0];
        var items = repos.OrderItems.ListByOrder(pendingOrder.Id);
        Assert.Equal(5, items.Count);

        // 原始行 + 加菜行 + 退菜留痕 + 临时菜品
        Assert.Single(items, i => i.ChangeType == ItemChangeType.Add);
        Assert.Single(items, i => i.ChangeType == ItemChangeType.Void);
        Assert.Equal(3, items.Count(i => i.ChangeType == ItemChangeType.Normal));

        // 临时菜品：置顶（负 seq）且不进厨房单
        var custom = items.Single(i => i.IsCustom);
        Assert.Equal("老板特调", custom.DishName);
        Assert.Equal(-1, custom.Seq);
        Assert.False(custom.PrintKitchen);
        Assert.Equal(8888, custom.PriceCent);

        // 加菜被退：退菜行指向加菜行
        var addRow = items.Single(i => i.ChangeType == ItemChangeType.Add);
        var voidRow = items.Single(i => i.ChangeType == ItemChangeType.Void);
        Assert.Equal(addRow.Id, voidRow.RefItemId);
        Assert.Equal(1, voidRow.ChangeQty);

        // 指向某行的退菜记录能查出来（算"被退了几份"靠它）
        Assert.Single(repos.OrderItems.ListVoidsFor(addRow.Id));
        Assert.Empty(repos.OrderItems.ListVoidsFor(voidRow.Id));

        // 有效行不含退菜留痕
        var effective = repos.OrderItems.ListEffectiveByOrder(pendingOrder.Id);
        Assert.Equal(4, effective.Count);
        Assert.DoesNotContain(effective, i => i.ChangeType == ItemChangeType.Void);

        // 名称快照：菜品改名也不影响历史单
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.DishName)));
    }

    [Fact]
    public void 支付流水与请求留痕能正确读出()
    {
        using var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath);
        var repos = new Repositories(connection);

        var transactions = repos.PayTransactions.All();
        Assert.Single(transactions);
        Assert.Equal(PaymentMethod.Cash, transactions[0].Method);
        Assert.Equal(PayStatus.Success, transactions[0].Status);
        Assert.Equal(2800, transactions[0].AmountCent);

        var logs = repos.PayLogs.All();
        Assert.Single(logs);
        Assert.Equal("micropay", logs[0].Api);
        Assert.Equal(200, logs[0].HttpStatus);
        Assert.Equal(118, logs[0].CostMs);
        Assert.True(logs[0].Ok);
        Assert.Contains("PROBE0001", logs[0].RequestXml, StringComparison.Ordinal);
    }

    /// <summary>
    /// 只读打开不得改动夹具 —— 现场库将来也是这个用法，读坏了就没法查证。
    /// </summary>
    [Fact]
    public void 只读打开不会改动夹具文件()
    {
        var before = new FileInfo(FixturePath);
        var lengthBefore = before.Length;
        var writeBefore = before.LastWriteTimeUtc;

        using (var connection = SqliteDatabaseFactory.OpenReadOnly(FixturePath))
        {
            var repos = new Repositories(connection);
            _ = repos.Orders.Count();
            _ = repos.OrderItems.Count();
        }

        SqliteConnection.ClearAllPools();

        var after = new FileInfo(FixturePath);
        Assert.Equal(lengthBefore, after.Length);
        Assert.Equal(writeBefore, after.LastWriteTimeUtc);
    }
}

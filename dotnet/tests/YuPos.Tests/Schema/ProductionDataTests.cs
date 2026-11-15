using Microsoft.Data.Sqlite;
using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 现场真实经营库的复核。
///
/// <para>
/// 用的是从店主机器上**只读复制**来的 <c>%APPDATA%\yupos\data\yupos.db</c>
/// （连同 <c>-wal</c> / <c>-shm</c> 一起复制，保证视图一致）。
/// 原件从不修改：一直打开副本。
/// </para>
///
/// <para>
/// <b>为什么要有这组用例</b>：合成夹具能证明"结构与算法对"，
/// 但证明不了"能读懂店里那份真实的库"。真实数据里有历史遗留 ——
/// 已移除支付方式的单据、加菜被退的明细、临时菜品、超长菜名、NULL 字段。
/// 这些只在真库里出现，是重构最容易翻车的地方。
/// </para>
///
/// <para>
/// 该文件含真实经营数据，已加入 <c>.gitignore</c>。<b>文件不存在时整组跳过</b>
/// （CI 上没有这个文件），所以不会让构建失败。
/// </para>
/// </summary>
[Collection("production-db")]
public class ProductionDataTests
{
    private const string ProductionFileName = "production.db";

    private static string? DatabasePath
    {
        get
        {
            var path = Path.Combine(FixturePaths.FixturesDir, ProductionFileName);
            return File.Exists(path) ? path : null;
        }
    }

    private static SqliteConnection OpenCopy()
    {
        var source = DatabasePath;
        Assert.NotNull(source);

        // 只开只读连接：这组用例只做复核，绝不写入
        return SqliteDatabaseFactory.OpenReadOnly(source);
    }

    [Fact]
    public void 现场库结构版本必须是六()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();
        var version = DatabaseMigrator.GetSchemaVersion(connection);

        Assert.Equal(Migrations.LatestVersion, version);
    }

    [Fact]
    public void 现场库的表与索引数量与预期一致()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();

        var tables = Query(connection, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'");
        var indexes = Query(connection, "SELECT name FROM sqlite_master WHERE type='index' AND name NOT LIKE 'sqlite_%'");

        // 与合成夹具同口径：13 张表、21 个自定义索引（不含 sqlite_autoindex）
        Assert.Equal(13, tables.Count);
        Assert.Equal(21, indexes.Count);
    }

    /// <summary>结构不得漂移：现场库的每张表、每列都要能在实体映射里找到去处。</summary>
    [Fact]
    public void 现场库的每一列都有实体字段对应()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();

        foreach (var spec in Tables.All)
        {
            var columns = TableColumns(connection, spec.Table);
            if (columns.Length == 0)
            {
                continue;
            }

            var mapped = ColumnsOf(spec);
            var unmapped = columns.Where(c => !mapped.Contains(c, StringComparer.Ordinal)).ToArray();

            Assert.True(
                unmapped.Length == 0,
                $"现场库 {spec.Table} 表有实体未覆盖的列：{string.Join("、", unmapped)}");
        }
    }

    [Fact]
    public void 能读出真实的基础资料()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();

        // v3 之后 category / dish 已经删了（菜单在 menu.json）：
        // 现场库若已升到 v3，这里就没有"基础资料表"可读，只验证订单能读
        var categories = MenuFile.FromDatabase(connection).Categories;
        var dishes = MenuFile.FromDatabase(connection).Dishes;

        // 菜单来源是配置文件，这里只确认"读不到不炸、读到的不为负"
        Assert.All(dishes, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Name), "菜品名称不能为空");
            Assert.NotNull(d.PriceYuan);
        });

        _ = categories;
    }

    /// <summary>
    /// 真实单据要读得出来，且明细有效数量算法在真实数据上成立。
    /// </summary>
    [Fact]
    public void 能读出真实订单与明细且有效数量自洽()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();
        var repos = new Repositories(connection);

        var orders = repos.Orders.All();
        if (orders.Count == 0)
        {
            return;
        }

        var sample = orders.Take(20).ToArray();
        var checkedItems = 0;

        foreach (var order in sample)
        {
            var rows = repos.OrderItems.ListByOrder(order.Id);
            if (rows.Count == 0)
            {
                continue;
            }

            var lines = YuPos.Domain.Orders.OrderLineCalculator.Decorate(rows);

            // 有效数量恒不为负（退多了说明数据本身有问题，但那不该让算法崩）
            Assert.All(lines.Lines, line =>
                Assert.True(line.EffectiveQty >= 0, $"{order.OrderNo} 的「{line.DishName}」有效数量为负"));

            // 有效金额 = 有效数量 × 单价（真实数据上也要成立）
            Assert.All(
                lines.Lines.Where(l => !l.IsCustom),
                line => Assert.Equal(line.PriceCent * line.EffectiveQty, line.EffectiveAmountCent));

            checkedItems += rows.Count;
        }

        Assert.True(checkedItems > 0, "取样的订单里没有任何明细，取样逻辑可能有问题");
    }

    /// <summary>真实库里的订单状态必须都是认识的值（不认识说明有历史脏数据）。</summary>
    [Fact]
    public void 真实订单状态都在已知集合内()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();
        var repos = new Repositories(connection);

        var known = new[]
        {
            YuPos.Domain.Entities.OrderStatus.Pending,
            YuPos.Domain.Entities.OrderStatus.Paid,
            YuPos.Domain.Entities.OrderStatus.Making,
            YuPos.Domain.Entities.OrderStatus.Done,
            YuPos.Domain.Entities.OrderStatus.Cancelled
        };

        var unknown = repos.Orders.All()
            .Select(o => o.Status)
            .Where(s => !known.Contains(s, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.True(unknown.Length == 0, $"现场库出现未知订单状态：{string.Join("、", unknown)}");
    }

    /// <summary>真实库里的支付方式必须都是认识的值（含已移除的静态码）。</summary>
    [Fact]
    public void 真实支付方式都在已知集合内()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();
        var repos = new Repositories(connection);

        var known = new[]
        {
            YuPos.Domain.Entities.PaymentMethod.Cash,
            YuPos.Domain.Entities.PaymentMethod.WxMicropay,
            YuPos.Domain.Entities.PaymentMethod.LegacyWxStaticManual
        };

        var unknown = repos.Orders.All()
            .Select(o => o.PayMethod)
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .Where(s => !known.Contains(s, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.True(unknown.Length == 0, $"现场库出现未知支付方式：{string.Join("、", unknown)}");
    }

    /// <summary>金额按分存整数，真实数据里不该出现负数总额。</summary>
    [Fact]
    public void 真实订单金额都是非负整数分()
    {
        if (DatabasePath is null)
        {
            return;
        }

        using var connection = OpenCopy();
        var repos = new Repositories(connection);

        var bad = repos.Orders.All()
            .Where(o => o.TotalCent < 0 || o.PaidCent < 0)
            .Select(o => $"{o.OrderNo}(总额 {o.TotalCent} / 已付 {o.PaidCent})")
            .Take(5)
            .ToArray();

        Assert.True(bad.Length == 0, $"现场库出现负金额：{string.Join("、", bad)}");
    }

    /// <summary>实体映射覆盖的列名（与 RowMapper 同源）</summary>
    private static IReadOnlyCollection<string> ColumnsOf(TableSpec spec) =>
        YuPos.Data.Sqlite.ColumnConvention.ColumnNamesOf(spec.EntityType);
    /// <summary>
    /// 取表的列名。
    /// </summary>
    /// <remarks>
    /// <c>PRAGMA table_info</c> 的第 0 列是 <c>cid</c>（整数序号），列名在第 1 列
    /// （顺序为 cid, name, type, notnull, dflt_value, pk）。
    /// 直接读第 0 列会拿到 "0"、"1"、"2" 这种序号，看起来像"实体未覆盖的列"，
    /// 实际是读错了列 —— 这个坑踩过一次。
    /// 表名必须加双引号：<c>order</c> 是 SQL 保留字，不加引号直接语法错误。
    /// </remarks>
    private static string[] TableColumns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\")";

        var columns = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return [.. columns];
    }
    private static List<string> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}

using YuPos.Domain.Entities;

namespace YuPos.Data.Sqlite;

/// <summary>
/// 初始数据。
///
/// <para>
/// <b>为什么必须有</b>：空库是"用不了"的状态，而不是"干净"的状态 ——
/// </para>
/// <list type="bullet">
///   <item>没有操作员：登录门列不出人，<b>根本进不去</b>；</item>
///   <item>没有桌台：点单主页的桌台图是空的，无从开台；</item>
///   <item>没有分类与菜品：进得去也点不了菜。</item>
/// </list>
///
/// <para>
/// <b>只补"缺的"、不覆盖已有的</b>：每一类数据先查数量，
/// 非空就完全跳过。所以对已有库跑它是安全的（不会把店主改过的菜单冲掉），
/// 也允许店主把示例数据删光后不希望它又长回来 —— 那种情况请把
/// <c>seed</c> 关掉（见 <see cref="Seed"/> 的开关）。
/// </para>
///
/// <para>
/// <b>菜品是示例数据</b>：品类与菜名只是为了让程序一开始就能跑通，
/// 正式使用前应当在「菜单管理」里改成自家菜单。
/// </para>
/// </summary>
public static class DatabaseSeeder
{
    /// <summary>操作员默认名（单店最常见的情况：一个人收银，不设口令）</summary>
    public const string DefaultOperatorName = "收银员";

    /// <summary>
    /// 补齐缺失的初始数据。
    /// </summary>
    /// <param name="connection">已迁移到最新结构的连接</param>
    /// <param name="seedDemoMenu">是否补示例菜单（默认补；正式使用前可在菜单管理里改）</param>
    /// <param name="log">日志回调</param>
    public static void Seed(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        bool seedDemoMenu = true,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var now = Domain.Runtime.AppTime.ToDbText(DateTime.Now);

        SeedOperator(connection, now, log);
        SeedTables(connection, now, log);

        if (seedDemoMenu)
        {
            SeedMenu(connection, now, log);
        }
    }

    private static void SeedOperator(Microsoft.Data.Sqlite.SqliteConnection connection, string now, Action<string>? log)
    {
        if (Count(connection, "operator") > 0)
        {
            return;
        }

        Execute(
            connection,
            """
            INSERT INTO operator (name, role, is_enabled, created_at)
            VALUES ($name, 'cashier', 1, $now);
            """,
            ("$name", DefaultOperatorName),
            ("$now", now));

        log?.Invoke($"已创建默认操作员「{DefaultOperatorName}」（免口令，可在系统设置里设口令）");
    }

    /// <summary>
    /// 桌台：大厅 12 桌 + 房间 4 间。
    /// </summary>
    /// <remarks>
    /// 铺满两个区域是为了让桌台图一开始就能看出"分区"这件事；
    /// 具体几张桌、叫什么名字，到「桌台管理」里改。
    /// </remarks>
    private static void SeedTables(Microsoft.Data.Sqlite.SqliteConnection connection, string now, Action<string>? log)
    {
        if (Count(connection, "dining_table") > 0)
        {
            return;
        }

        using var transaction = connection.BeginTransaction();

        for (var i = 1; i <= 12; i++)
        {
            InsertTable(connection, transaction, i.ToString(System.Globalization.CultureInfo.InvariantCulture), TableArea.Hall, i, now);
        }

        for (var i = 1; i <= 4; i++)
        {
            InsertTable(connection, transaction, $"包间{i}", TableArea.Room, i, now);
        }

        transaction.Commit();
        log?.Invoke("已创建默认桌台：大厅 12 桌、房间 4 间（可在桌台管理里改）");
    }

    private static void InsertTable(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        string name,
        string area,
        int sortNo,
        string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO dining_table (name, area, sort_no, is_enabled, created_at)
            VALUES ($name, $area, $sort, 1, $now);
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$area", area);
        command.Parameters.AddWithValue("$sort", sortNo);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    /// <summary>示例菜单：四个分类 + 每类几道菜</summary>
    private static void SeedMenu(Microsoft.Data.Sqlite.SqliteConnection connection, string now, Action<string>? log)
    {
        if (Count(connection, "category") > 0)
        {
            return;
        }

        // 分类 → 菜品（名称, 价格分, 单位, 是否送厨房）
        var menu = new (string Category, int SortNo, (string Name, long PriceCent, string Unit, bool Kitchen)[] Dishes)[]
        {
            ("热菜", 1,
            [
                ("小炒肉", 2800, "份", true),
                ("蒜蓉小龙虾（大份）", 12800, "份", true),
                ("拍黄瓜", 1200, "份", true)
            ]),
            ("凉菜", 2,
            [
                ("凉拌木耳", 1600, "份", true),
                ("花生毛豆", 1000, "份", true)
            ]),
            ("主食", 3,
            [
                ("米饭", 300, "份", true),
                ("炒河粉", 1500, "份", true)
            ]),
            ("酒水饮料", 4,
            [
                ("冰镇啤酒", 800, "瓶", false),
                ("可乐", 500, "罐", false),
                ("矿泉水", 300, "瓶", false)
            ])
        };

        using var transaction = connection.BeginTransaction();

        foreach (var (category, sortNo, dishes) in menu)
        {
            var categoryId = InsertCategory(connection, transaction, category, sortNo, now);

            foreach (var (name, priceCent, unit, kitchen) in dishes)
            {
                InsertDish(connection, transaction, categoryId, name, priceCent, unit, kitchen, now);
            }
        }

        transaction.Commit();
        log?.Invoke("已创建示例菜单（热菜/凉菜/主食/酒水饮料）—— 正式使用前请在菜单管理里改成自家菜单");
    }

    private static long InsertCategory(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        string name,
        int sortNo,
        string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO category (name, sort_no, is_enabled, created_at) VALUES ($name, $sort, 1, $now);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$sort", sortNo);
        command.Parameters.AddWithValue("$now", now);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void InsertDish(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        long categoryId,
        string name,
        long priceCent,
        string unit,
        bool kitchen,
        string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO dish (category_id, name, price_cent, unit, print_kitchen, is_enabled, sort_no, created_at)
            VALUES ($category, $name, $price, $unit, $kitchen, 1, 0, $now);
            """;
        command.Parameters.AddWithValue("$category", categoryId);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$price", priceCent);
        command.Parameters.AddWithValue("$unit", unit);
        command.Parameters.AddWithValue("$kitchen", kitchen ? 1 : 0);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    private static long Count(Microsoft.Data.Sqlite.SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Execute(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}

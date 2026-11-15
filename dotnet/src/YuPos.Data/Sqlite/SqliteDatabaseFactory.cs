using Microsoft.Data.Sqlite;

namespace YuPos.Data.Sqlite;

/// <summary>
/// 数据库连接的建立方式。
///
/// <para>PRAGMA 的选择与旧版 Node 侧逐条对齐，改动前先想清楚后果：</para>
/// <list type="bullet">
///   <item><c>journal_mode = WAL</c>：允许读写并发。收银台在收款的同时后台可能在写日志，
///     没有 WAL 会互相阻塞甚至报 database is locked。副作用是产生
///     <c>-wal</c>/<c>-shm</c> 两个文件，<b>备份必须三个一起拷</b>。</item>
///   <item><c>synchronous = NORMAL</c>：WAL 下这个档位在"掉电可能丢最后几条事务"
///     与"每次提交都 fsync 太慢"之间取平衡。收银场景可接受（丢的顶多是刚写的日志）。</item>
///   <item><c>foreign_keys = ON</c>：SQLite 默认<b>不</b>强制外键，必须显式打开。
///     关着的话订单明细可能挂到不存在的订单上。</item>
///   <item><c>busy_timeout = 5000</c>：遇到锁先等 5 秒再报错，避免高峰期偶发失败。</item>
///   <item><c>temp_store = MEMORY</c>：临时表放内存，排序更快（订单列表的分页查询会用到）。</item>
/// </list>
/// </summary>
public static class SqliteDatabaseFactory
{
    /// <summary>
    /// 本程序在库文件里留下的谱系指纹（<c>PRAGMA application_id</c>）。
    /// </summary>
    /// <remarks>
    /// 值是 "YPOS" 的 ASCII。<b>不是安全机制，是防误用</b>：
    /// 有人把别的 SQLite 文件放到库路径上（或恢复备份时弄错了文件）时，
    /// 程序会在打开阶段明确说"这份库不是本程序建的"，而不是在错结构上读写、
    /// 报出一堆 <c>no such column</c>。
    /// </remarks>
    public const int ApplicationId = 0x5950_4F53;

    /// <summary>只读打开（用于验证旧库、比对结构；绝不写现场数据）</summary>
    public static SqliteConnection OpenReadOnly(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private
        }.ToString());

        connection.Open();
        // 只读连接上加写类 PRAGMA 会失败，这里只设查询相关的
        Execute(connection, "PRAGMA foreign_keys = ON;");
        Execute(connection, "PRAGMA busy_timeout = 5000;");
        Execute(connection, "PRAGMA temp_store = MEMORY;");
        return connection;
    }

    /// <summary>读写打开（不存在则创建）</summary>
    /// <exception cref="InvalidOperationException">文件是别的程序建的 SQLite 库</exception>
    public static SqliteConnection OpenReadWrite(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private
        }.ToString());

        connection.Open();
        Execute(
            connection,
            """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            PRAGMA temp_store = MEMORY;
            """);

        ClaimOwnership(connection, file);
        return connection;
    }

    /// <summary>
    /// 认领这个库：写指纹；发现是别人的库就明确拒绝。
    /// </summary>
    /// <remarks>
    /// <b>为什么 application_id == 0 不算"别人的库"</b>：本程序在加这个标记之前
    /// 建的库（也就是现场所有存量库）都是 0。所以 0 一律视为"自己的老库"并补写指纹；
    /// 只有<b>非 0 且不等于本程序</b>时才拒绝。
    /// <para>
    /// 遗留限制：更早的旧谱系（v6 那批）也是 0，光靠这个标记区分不出来 ——
    /// 那需要按结构做指纹，与"旧库只读导出"一起排期。
    /// </para>
    /// </remarks>
    private static void ClaimOwnership(SqliteConnection connection, string file)
    {
        var existing = ReadApplicationId(connection);

        if (existing == ApplicationId)
        {
            return;
        }

        if (existing != 0)
        {
            throw new InvalidOperationException(
                $"这份文件不是 yupos 的数据库（application_id = 0x{existing:X8}）：{file}\n\n"
                + "请确认路径没弄错；如果是要恢复备份，关掉程序再把备份文件复制过来。");
        }

        Execute(connection, $"PRAGMA application_id = {ApplicationId};");
    }

    private static int ReadApplicationId(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA application_id;";

        return Convert.ToInt32(command.ExecuteScalar() ?? 0, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

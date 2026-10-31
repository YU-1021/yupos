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
        return connection;
    }

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

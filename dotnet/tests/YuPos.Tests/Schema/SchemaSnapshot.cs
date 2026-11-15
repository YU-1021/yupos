using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace YuPos.Tests.Schema;

/// <summary>
/// 把 SQLite 库的**结构**规范化成确定性文本，作为结构基准。
///
/// <para>为什么不用二进制库当基准：现场库含真实经营数据，不能入库；
/// 而"结构有没有漂移"完全可以用纯文本表达。规范化成文本后可以入库，
/// CI 上也能验证，且不含任何经营数据。</para>
///
/// <para><b>规范化必须确定性</b>，否则会出现"其实一样却判定不同"的假失败。
/// 规则如下，改动这里等于改动基准的含义，要连基准文件一起更新：</para>
/// <list type="bullet">
///   <item>表按名字排序；列按 cid；外键按 id 再 seq；索引按名字；索引列按 seqno</item>
///   <item>默认值为 NULL 时写 <c>NULL</c>，否则原样写 SQLite 返回的字符串</item>
///   <item>每行一条固定格式记录，避免空白差异造成假失败</item>
/// </list>
///
/// <para>
/// 基准文件由 <c>UPDATE_SCHEMA_BASELINE=1 dotnet test</c> 生成
/// （见 <see cref="SchemaBaseline"/>）。
/// </para>
/// </summary>
internal static class SchemaSnapshot
{
    public static string Capture(SqliteConnection connection)
    {
        var builder = new StringBuilder();

        var version = Scalar(connection, "PRAGMA user_version;");
        var tables = Query(connection,
                """
                SELECT name FROM sqlite_master
                 WHERE type='table' AND name NOT LIKE 'sqlite_%'
                 ORDER BY name
                """)
            .Select(r => (string)r[0]!)
            .ToArray();

        builder.Append("schema-version=").Append(version).Append('\n');
        builder.Append("tables=").Append(tables.Length).Append('\n');

        foreach (var table in tables)
        {
            builder.Append("table|").Append(table).Append('\n');

            // 列
            foreach (var row in Query(connection, $"PRAGMA table_info(\"{table}\");"))
            {
                var defaultValue = row[4] is DBNull or null
                    ? "NULL"
                    : Convert.ToString(row[4], CultureInfo.InvariantCulture);
                builder.Append("  column|cid=").Append(row[0])
                    .Append("|name=").Append(row[1])
                    .Append("|type=").Append(row[2])
                    .Append("|notnull=").Append(row[3])
                    .Append("|default=").Append(defaultValue)
                    .Append("|pk=").Append(row[5])
                    .Append('\n');
            }

            // 外键：id, seq, table, from, to, on_update, on_delete, match
            foreach (var row in Query(connection, $"PRAGMA foreign_key_list(\"{table}\");")
                         .OrderBy(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture))
                         .ThenBy(r => Convert.ToInt64(r[1], CultureInfo.InvariantCulture)))
            {
                builder.Append("  fk|id=").Append(row[0])
                    .Append("|seq=").Append(row[1])
                    .Append("|table=").Append(row[2])
                    .Append("|from=").Append(row[3])
                    .Append("|to=").Append(row[4])
                    .Append("|on_update=").Append(row[5])
                    .Append("|on_delete=").Append(row[6])
                    .Append("|match=").Append(row[7])
                    .Append('\n');
            }

            // 索引：name, unique, origin, partial, columns（按 seqno 拼 "seqno:col"）
            var indexes = Query(connection, $"PRAGMA index_list(\"{table}\");")
                .OrderBy(r => (string)r[1]!, StringComparer.Ordinal)
                .ToArray();

            foreach (var index in indexes)
            {
                var indexName = (string)index[1]!;
                var columns = string.Join(
                    ',',
                    Query(connection, $"PRAGMA index_info(\"{indexName}\");")
                        .OrderBy(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture))
                        .Select(r => $"{r[0]}:{(r[2] is DBNull or null ? "(expr)" : r[2])}"));

                builder.Append("  index|name=").Append(indexName)
                    .Append("|unique=").Append(index[2])
                    .Append("|origin=").Append(index[3])
                    .Append("|partial=").Append(index[4])
                    .Append("|columns=").Append(columns)
                    .Append('\n');
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 抓 <c>sqlite_master</c> 里的原始 DDL 文本（表 / 索引 / 视图 / 触发器）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它</b>：<see cref="Capture"/> 读的是 <c>PRAGMA table_info</c>，
    /// 而它<b>看不到 CHECK 约束</b>。v4 给六个金额列加的"不许为负"就在这个盲区里 ——
    /// 有人顺手删掉一个 <c>CHECK</c>，基准快照完全不会红。
    /// </para>
    /// <para>
    /// 这里按 <c>type|name|sql</c> 原样记录，并把换行与连续空白压成单个空格：
    /// 让 SQL 的排版改动不制造假失败，而"约束少了一条"一定是真 diff。
    /// </para>
    /// </remarks>
    public static string CaptureDdl(SqliteConnection connection)
    {
        var builder = new StringBuilder();

        foreach (var row in Query(connection,
                     """
                     SELECT type, name, IFNULL(sql, '')
                       FROM sqlite_master
                      WHERE name NOT LIKE 'sqlite_%'
                      ORDER BY type, name
                     """))
        {
            var sql = Normalize(Convert.ToString(row[2], CultureInfo.InvariantCulture));

            builder.Append("ddl|").Append(row[0])
                .Append('|').Append(row[1])
                .Append('|').Append(sql)
                .Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>把 SQL 压成单行：排版变了不算漂移，约束变了才算</summary>
    private static string Normalize(string? sql) =>
        string.IsNullOrWhiteSpace(sql)
            ? string.Empty
            : string.Join(
                ' ',
                sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static object Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() ?? 0;
    }

    private static List<object?[]> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();

        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }
}

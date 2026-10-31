using System.Globalization;
using Microsoft.Data.Sqlite;

namespace YuPos.Data.Sqlite;

/// <summary>
/// 单表仓储的通用实现。
///
/// <para>为什么做成通用的：13 张表的增删改查完全同构，写 13 遍只会让"某一处漏了字段"
/// 这种错误变得难以发现。这里用列名约定 + 一次实现，配合
/// <c>EntityColumnCoverageTests</c> 保证实体与表结构永不漂移。</para>
///
/// <para><b>不做的事</b>：这里只做单表读写，不含任何业务判断。
/// 业务规则属于 <c>YuPos.Domain</c>，仓储只负责搬数据。</para>
/// </summary>
/// <typeparam name="T">实体类型（需有无参构造）</typeparam>
public class SqliteRepository<T>
    where T : class, new()
{
    private readonly SqliteConnection _connection;
    private readonly string _table;
    private readonly string _keyColumn;
    private readonly string _quotedTable;

    /// <param name="connection">已打开的连接（仓储不负责开关连接）</param>
    /// <param name="table">表名。SQL 保留字（如 <c>order</c>）会自动加引号</param>
    /// <param name="keyColumn">主键列（单列主键；复合主键表请用专用方法）</param>
    public SqliteRepository(SqliteConnection connection, string table, string keyColumn)
    {
        _connection = connection;
        _table = table;
        _keyColumn = keyColumn;
        _quotedTable = Quote(table);
    }

    protected SqliteConnection Connection => _connection;

    protected string Table => _table;

    /// <summary>按主键取值；不存在返回 null</summary>
    public T? GetByKey(object key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {_quotedTable} WHERE {Quote(_keyColumn)} = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", Normalize(key));

        using var reader = command.ExecuteReader();
        return reader.Read() ? RowMapper.Map<T>(reader) : null;
    }

    /// <summary>全部行，按主键排序（保证结果稳定，便于比对与测试）</summary>
    public IReadOnlyList<T> All(int? limit = null)
    {
        using var command = _connection.CreateCommand();
        command.CommandText =
            $"SELECT * FROM {_quotedTable} ORDER BY {Quote(_keyColumn)}" +
            (limit is > 0 ? " LIMIT $limit;" : ";");
        if (limit is > 0)
        {
            command.Parameters.AddWithValue("$limit", limit.Value);
        }

        return ReadAll(command);
    }

    public long Count()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {_quotedTable};";
        return System.Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 插入一行。自增主键表会回填 <c>Id</c> 属性（若存在），并返回新 id（无自增列时返回 0）。
    /// </summary>
    public long Insert(T entity)
    {
        var properties = ColumnConvention.MappableProperties(typeof(T))
            // 自增主键交给 SQLite 生成，不参与插入
            .Where(p => !IsAutoIncrementKey(p.Name))
            .ToArray();

        if (properties.Length == 0)
        {
            throw new InvalidOperationException($"{typeof(T).Name} 没有可插入的列。");
        }

        var columns = string.Join(", ", properties.Select(p => Quote(ColumnConvention.ToColumn(p.Name))));
        var parameters = string.Join(", ", properties.Select((_, i) => $"$p{i}"));

        using var command = _connection.CreateCommand();
        command.CommandText =
            $"INSERT INTO {_quotedTable} ({columns}) VALUES ({parameters}); SELECT last_insert_rowid();";

        for (var i = 0; i < properties.Length; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", ToDbValue(properties[i].GetValue(entity)));
        }

        var newId = System.Convert.ToInt64(command.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);

        var idProperty = typeof(T).GetProperty("Id");
        if (idProperty is not null && idProperty.CanWrite && newId > 0)
        {
            idProperty.SetValue(entity, newId);
        }

        return newId;
    }

    /// <summary>按主键更新一行（主键列不参与 SET）</summary>
    public int Update(T entity, object key)
    {
        var properties = ColumnConvention.MappableProperties(typeof(T))
            .Where(p => !string.Equals(
                ColumnConvention.ToColumn(p.Name), _keyColumn, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (properties.Length == 0)
        {
            return 0;
        }

        var assignments = string.Join(
            ", ",
            properties.Select((p, i) => $"{Quote(ColumnConvention.ToColumn(p.Name))} = $p{i}"));

        using var command = _connection.CreateCommand();
        command.CommandText = $"UPDATE {_quotedTable} SET {assignments} WHERE {Quote(_keyColumn)} = $key;";

        for (var i = 0; i < properties.Length; i++)
        {
            command.Parameters.AddWithValue($"$p{i}", ToDbValue(properties[i].GetValue(entity)));
        }

        command.Parameters.AddWithValue("$key", Normalize(key));
        return command.ExecuteNonQuery();
    }

    public int Delete(object key)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"DELETE FROM {_quotedTable} WHERE {Quote(_keyColumn)} = $key;";
        command.Parameters.AddWithValue("$key", Normalize(key));
        return command.ExecuteNonQuery();
    }

    /// <summary>执行一条查询并把所有行映射成实体（供子类扩展专用查询）</summary>
    protected IReadOnlyList<T> Query(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, ToDbValue(value));
        }

        return ReadAll(command);
    }

    /// <summary>执行一条只返回单值的查询（供子类扩展专用统计）</summary>
    protected object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, ToDbValue(value));
        }

        return command.ExecuteScalar();
    }

    private static IReadOnlyList<T> ReadAll(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(RowMapper.Map<T>(reader));
        }

        return rows;
    }

    private static bool IsAutoIncrementKey(string propertyName) =>
        string.Equals(propertyName, "Id", StringComparison.Ordinal);

    /// <summary>
    /// 把 CLR 值转成 SQLite 能存的值。
    /// 布尔统一转 0/1（SQLite 没有布尔类型，旧库也是这么存的）。
    /// </summary>
    private static object ToDbValue(object? value) => value switch
    {
        null => DBNull.Value,
        bool b => b ? 1L : 0L,
        _ => value
    };

    private static object Normalize(object key) => key ?? throw new ArgumentNullException(nameof(key));

    /// <summary>给标识符加引号，避免 <c>order</c> 这类保留字报错</summary>
    private static string Quote(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    /// <summary>实体对应哪张表（供诊断与测试使用）</summary>
    public override string ToString() =>
        $"{GetType().Name}<{typeof(T).Name}>({_table}, key={_keyColumn})";
}

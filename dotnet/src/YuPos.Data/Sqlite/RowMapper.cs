using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace YuPos.Data.Sqlite;

/// <summary>
/// 把查询结果行映射成实体。
///
/// <para>支持的 CLR 类型刻意保持很少（<c>long</c>/<c>long?</c>/<c>string</c>/<c>string?</c>/
/// <c>bool</c>/<c>bool?</c>）—— 数据库里只有 INTEGER 与 TEXT 两种列，
/// 金额是「分」的整数，时间是本地时间字符串。
/// 遇到不支持的类型<b>直接抛异常</b>，而不是悄悄转成默认值：
/// 静默的类型错误在收银系统里会变成金额错误。</para>
/// </summary>
internal static class RowMapper
{
    public static T Map<T>(SqliteDataReader reader)
        where T : new()
    {
        var entity = new T();
        Populate(reader, entity);
        return entity;
    }

    public static void Populate<T>(SqliteDataReader reader, T entity)
    {
        var properties = ColumnConvention.MappableProperties(typeof(T));
        var byColumn = new Dictionary<string, PropertyInfo>(properties.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var property in properties)
        {
            byColumn[ColumnConvention.ToColumn(property.Name)] = property;
        }

        for (var i = 0; i < reader.FieldCount; i++)
        {
            var column = reader.GetName(i);
            if (!byColumn.TryGetValue(column, out var property))
            {
                // 查询返回了实体里没有的列：多半是 SELECT * 遇到了新列。
                // 不报错是有意的 —— 只读旧库做诊断时不该因为多了列就崩。
                continue;
            }

            var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
            property.SetValue(entity, Convert(value, property.PropertyType, column));
        }
    }

    private static object? Convert(object? value, Type targetType, string column)
    {
        var underlying = Nullable.GetUnderlyingType(targetType);
        var isNullable = underlying is not null;
        var type = underlying ?? targetType;

        if (value is null)
        {
            if (!isNullable && type.IsValueType)
            {
                throw new InvalidOperationException(
                    $"列 {column} 为 NULL，但属性类型 {targetType.Name} 不可为空。");
            }

            return null;
        }

        if (type == typeof(long))
        {
            return System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        if (type == typeof(string))
        {
            return System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (type == typeof(bool))
        {
            // SQLite 没有布尔类型，统一按 0/1 存
            return System.Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0;
        }

        throw new InvalidOperationException(
            $"列 {column} 的类型 {targetType.Name} 不被 RowMapper 支持。" +
            "数据库里只有 INTEGER 与 TEXT，请把实体属性改成 long / string / bool（或它们的可空版）。");
    }
}

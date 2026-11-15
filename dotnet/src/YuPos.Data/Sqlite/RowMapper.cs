using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using YuPos.Data.Diagnostics;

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

    /// <summary>
    /// 把库里的值转成实体属性类型。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>类型不符不再让整次读取炸掉</b>：原来直接 <c>Convert.ToInt64</c>，
    /// 某天有人手工把 <c>qty</c> 写成 <c>'2'</c>（文本）或空串，读订单就抛
    /// <c>FormatException</c> 穿透到全局兜底 → 整页重建 + "刚才有一次操作出错了"，
    /// 而真正原因（某一行数据脏了）根本不会出现在界面上。
    /// </para>
    /// <para>
    /// 现在：能转就转；转不了返回类型默认值（数值 0 / 文本空串 / false），
    /// 并记一条告警（同一条只记一次，避免一次翻页刷几十条）。
    /// </para>
    /// <para>
    /// <b>为什么不静默吞掉数值转换失败</b>：金额按 0 算是"错得很安静"，比报错更糟 ——
    /// 所以这类问题会同时出现在启动告警列表（自检面板）里，看得见。
    /// </para>
    /// </remarks>
    private static object? Convert(object? value, Type targetType, string column)
    {
        var underlying = Nullable.GetUnderlyingType(targetType);
        var isNullable = underlying is not null;
        var type = underlying ?? targetType;

        if (value is null)
        {
            if (!isNullable && type.IsValueType)
            {
                // NULL 落到非空值类型：这是结构问题（列可空、属性不可空），仍然要明确报
                throw new InvalidOperationException(
                    $"列 {column} 为 NULL，但属性类型 {targetType.Name} 不可为空。");
            }

            return null;
        }

        if (type == typeof(long))
        {
            return TryOnce(
                column,
                "整数",
                () => System.Convert.ToInt64(value, CultureInfo.InvariantCulture),
                0L);
        }

        if (type == typeof(string))
        {
            return TryOnce(
                column,
                "文本",
                () => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
                string.Empty);
        }

        if (type == typeof(bool))
        {
            // SQLite 没有布尔类型，统一按 0/1 存
            return TryOnce(
                column,
                "布尔",
                () => System.Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0,
                false);
        }

        throw new InvalidOperationException(
            $"列 {column} 的类型 {targetType.Name} 不被 RowMapper 支持。" +
            "数据库里只有 INTEGER 与 TEXT，请把实体属性改成 long / string / bool（或它们的可空版）。");
    }

    /// <summary>转换一次；失败时记告警并给默认值</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "读数据不该因为某一行脏就整次失败：记告警 + 给默认值，让人能进程序看到告警。")]
    private static object TryOnce<T>(string column, string expected, Func<T> convert, T fallback)
    {
        try
        {
            return convert()!;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            // DataWarnings 自己按消息去重：同一条列同一种原因只会留一条，
            // 一次翻页撞上几百行同样的脏数据也不会刷屏
            DataWarnings.Add($"列 {column} 的值与预期类型（{expected}）不符，已按默认值读取：{ex.Message}");

            return fallback!;
        }
    }
}

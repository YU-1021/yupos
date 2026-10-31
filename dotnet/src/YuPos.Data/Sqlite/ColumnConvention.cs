using System.Reflection;

namespace YuPos.Data.Sqlite;

/// <summary>
/// 实体属性名（PascalCase）与数据库列名（snake_case）之间的约定。
///
/// <para>规则很简单：每个大写字母前插一个下划线并转小写，首字母除外。
/// <c>OrderNo</c> ↔ <c>order_no</c>，<c>CostMs</c> ↔ <c>cost_ms</c>，<c>Id</c> ↔ <c>id</c>。</para>
///
/// <para><b>已知局限</b>：连续大写缩写会被拆成单字母（<c>APICode</c> → <c>a_p_i_code</c>）。
/// 本项目没有这种命名；万一将来出现，<c>EntityColumnCoverageTests</c> 会立刻报出
/// "属性找不到对应列"，不会静默错位。</para>
///
/// <para>为什么用约定而不是逐字段手写映射：13 张表、上百个字段，
/// 手写映射表容易漏字段且很难审出漏了哪个；约定 + 完整性测试反而更安全。</para>
/// </summary>
public static class ColumnConvention
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();

    /// <summary>属性名 → 列名</summary>
    public static string ToColumn(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(propertyName.Length + 4);
        for (var i = 0; i < propertyName.Length; i++)
        {
            var ch = propertyName[i];
            if (char.IsUpper(ch))
            {
                if (i > 0)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 可读写的公开实例属性（缓存，避免每次映射都反射）。
    /// </summary>
    /// <remarks>
    /// <b>缓存必须是线程安全的</b>：这个方法在每次读写库时都会走，
    /// 而应用里会有后台线程（支付轮询、打印队列）与界面线程同时用仓储。
    /// 早先用普通 <c>Dictionary</c> 当缓存，多线程首次访问同一类型时
    /// 会抛"集合状态已损坏"（并发写把内部结构搞坏了）——
    /// 这是并行跑测试时暴露出来的真实缺陷。
    /// 用 <c>ConcurrentDictionary</c> 的 GetOrAdd 保证只算一次且不出错。
    /// </remarks>
    public static PropertyInfo[] MappableProperties(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return PropertyCache.GetOrAdd(type, static t => t
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray());
    }

    /// <summary>该类型上所有属性对应的列名集合</summary>
    public static IReadOnlySet<string> ColumnNamesOf(Type type) =>
        MappableProperties(type).Select(p => ToColumn(p.Name)).ToHashSet(StringComparer.Ordinal);
}

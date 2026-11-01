namespace YuPos.Domain.Orders;

/// <summary>
/// 份数编号（①②③…）。
///
/// <para>
/// <b>为什么要编号</b>：同一样菜点两份是<b>两行</b>，两份可以各写各的备注
/// （一份少辣、一份免葱）。没有编号的话，厨师拿到两张"小炒肉"的纸，
/// 不知道哪张对应哪一份，也没法把备注对上号。
/// </para>
///
/// <para>
/// 编的是<b>同菜名在该单里的第几份</b>（按出现顺序），
/// 而不是"这一行有几份" —— 所以编号在整单范围内唯一，
/// 点菜页看到 ① 就知道厨房那张纸也是 ①。
/// </para>
///
/// <para>
/// 只有一份时<b>不加编号</b>：一张纸上孤零零一个 ① 徒增噪音，
/// 也容易让人以为还有 ② 没打出来。
/// </para>
/// </summary>
public static class PortionNumber
{
    /// <summary>带圈数字可用的最大编号（① = U+2460，⑳ = U+2473）</summary>
    public const long MaxCircled = 20;

    /// <summary>把 1 变成 ①</summary>
    public static string Circled(long n) =>
        n is >= 1 and <= MaxCircled
            ? ((char)('\u2460' + n - 1)).ToString()
            : $"({n})";

    /// <summary>
    /// 给一串菜名算出每一行的编号标签。
    /// </summary>
    /// <param name="dishNames">按显示顺序的菜名（同一道菜出现几次就是几份）</param>
    /// <returns>
    /// 与输入等长的标签数组：某道菜只有一份时该位置是空串，
    /// 两份以上则依次是 ① ② ……（超过 20 用 <c>(21)</c> 兜底）。
    /// </returns>
    public static IReadOnlyList<string> Labels(IReadOnlyList<string> dishNames)
    {
        ArgumentNullException.ThrowIfNull(dishNames);

        // 先数出每道菜的总份数
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in dishNames)
        {
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        var seen = new Dictionary<string, long>(StringComparer.Ordinal);
        var labels = new string[dishNames.Count];

        for (var i = 0; i < dishNames.Count; i++)
        {
            var name = dishNames[i];
            seen[name] = seen.GetValueOrDefault(name) + 1;

            // 只有一份时不编号
            labels[i] = counts[name] > 1 ? Circled(seen[name]) : string.Empty;
        }

        return labels;
    }

    /// <summary>
    /// 菜名 + 编号（<c>小炒肉 ①</c>）；没有编号时就是菜名本身。
    /// </summary>
    public static string WithLabel(string dishName, string? label) =>
        string.IsNullOrEmpty(label) ? dishName : $"{dishName} {label}";
}

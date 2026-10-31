using System.Globalization;

namespace YuPos.Domain.Orders;

/// <summary>
/// 桌号规范化与排序。
/// </summary>
/// <remarks>
/// <para>
/// 大排档场景桌号只需纯数字（1、2、3…），留空表示打包带走。
/// </para>
/// <para>
/// <b>为什么限定数字</b>：桌号要参与排序与按桌筛选。
/// 允许自由文本的话，"12 号桌"会排到"2 号桌"前面，看板一眼看过去就是乱的。
/// </para>
/// </remarks>
public static class TableNumber
{
    /// <summary>数字桌号的最大长度</summary>
    public const int MaxDigits = 4;

    /// <summary>
    /// 规范化桌号。
    /// </summary>
    /// <returns>规范化后的桌号；空值/空白返回 null（表示打包带走）</returns>
    /// <exception cref="DomainValidationException">不是 1~4 位纯数字</exception>
    public static string? Normalize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > MaxDigits || !text.All(char.IsAsciiDigit))
        {
            throw new DomainValidationException("桌号只能是 1~4 位数字，或留空（打包带走）");
        }

        return text;
    }

    /// <summary>
    /// 桌号排序键：数字升序；空桌号（打包）排最后。
    /// </summary>
    public static long SortKey(string? tableNo)
    {
        if (string.IsNullOrWhiteSpace(tableNo))
        {
            return long.MaxValue;
        }

        return long.TryParse(tableNo.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : long.MaxValue - 1;
    }

    /// <summary>界面展示文案</summary>
    public static string Display(string? tableNo) =>
        string.IsNullOrWhiteSpace(tableNo) ? "打包带走" : $"{tableNo} 号桌";
}

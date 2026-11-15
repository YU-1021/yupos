using System.Globalization;

namespace YuPos.Domain.Orders;

/// <summary>
/// 桌号规范化与排序。
/// </summary>
/// <remarks>
/// <para>
/// 桌号是店主自己起的名字：<c>1</c>、<c>12</c>、<c>A3</c>、<c>包间1</c>、<c>外摆2</c> 都合法；
/// 留空表示打包带走。
/// </para>
/// <para>
/// <b>2026-11-15 放宽（原来只允许 1~4 位纯数字）</b>：桌台管理页允许店主把桌叫「包间1」，
/// 程序自己的默认数据里也确实是「包间1」~「包间4」—— 而那四个桌<b>一点就报错、根本开不了台</b>。
/// 规则与默认数据自相矛盾，错的是规则：这里改成"短文本"，把该拦的拦住即可
/// （不能有空格/控制字符、不超过 8 个字）。
/// </para>
/// <para>
/// <b>排序仍然按数字优先</b>：纯数字桌号按数值排（"12" 在 "2" 之后），
/// 文本桌号排在数字之后 —— 看板上"数字桌在前、包间在后"才符合直觉。
/// </para>
/// </remarks>
public static class TableNumber
{
    /// <summary>桌号的最大长度（够写「包间1」「外摆01」）</summary>
    public const int MaxLength = 8;

    /// <summary>
    /// 规范化桌号。
    /// </summary>
    /// <returns>规范化后的桌号；空值/空白返回 null（表示打包带走）</returns>
    /// <exception cref="DomainValidationException">过长，或含空格/控制字符</exception>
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

        if (text.Length > MaxLength)
        {
            throw new DomainValidationException(
                $"桌号最多 {MaxLength} 个字（现在 {text.Length} 个），或留空（打包带走）");
        }

        if (text.Any(char.IsWhiteSpace) || text.Any(char.IsControl))
        {
            // 中间带空格的桌号在筛选、小票对齐、按桌统计里都是麻烦
            throw new DomainValidationException("桌号里不能有空格或控制字符，或留空（打包带走）");
        }

        return text;
    }

    /// <summary>
    /// 桌号排序键：数字桌按数值升序，文本桌次之，空桌号（打包）最后。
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
    public static string Display(string? tableNo)
    {
        if (string.IsNullOrWhiteSpace(tableNo))
        {
            return "打包带走";
        }

        // 纯数字读作"6 号桌"；文本桌号本身就是名字（"包间1"），再加"号桌"就别扭了
        return tableNo.Trim().All(char.IsAsciiDigit)
            ? $"{tableNo.Trim()} 号桌"
            : tableNo.Trim();
    }
}

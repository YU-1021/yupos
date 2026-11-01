using System.Globalization;

namespace YuPos.Domain;

/// <summary>
/// 金额表示与显示。
/// </summary>
/// <remarks>
/// <para>
/// <b>金额一律用「分」的整数表示</b>（<see cref="long"/>），对齐微信 <c>total_fee</c> 的口径。
/// 绝不用浮点：<c>0.1 + 0.2 != 0.3</c> 这类问题在收银系统里就是账对不上。
/// </para>
/// <para>
/// 只在最终显示时才转成"元"，且固定两位小数。
/// </para>
/// </remarks>
public static class Money
{
    /// <summary>1 元 = 100 分</summary>
    public const long CentsPerYuan = 100;

    /// <summary>分 → 元文本，固定两位小数（如 <c>12800</c> → <c>"128.00"</c>）</summary>
    /// <remarks>
    /// 必须固定区域性：中文/其它区域下小数分隔符可能不是 '.'，
    /// 而小票上出现"128,00"会让顾客与收银员都读错。
    /// </remarks>
    public static string ToYuanText(long cents) =>
        (cents / (decimal)CentsPerYuan).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>分 → 带货币符号的文本（如 <c>"￥128.00"</c>）</summary>
    public static string ToYuanWithSymbol(long cents) => $"￥{ToYuanText(cents)}";

    /// <summary>元 → 分。用于解析用户输入（保留给界面与导入场景）</summary>
    public static long FromYuan(decimal yuan) =>
        (long)Math.Round(yuan * CentsPerYuan, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 解析用户输入的金额文本（如 <c>"88"</c> / <c>"88.5"</c> / <c>"88.50"</c>）→ 分。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 刻意<b>只接受纯数字</b>：货币符号、单位、"优惠"之类的字样一律不收。
    /// 收银台上输错一个字就是钱错，宁可让他重输也不要猜。
    /// </para>
    /// <para>
    /// 小数最多两位（分是人民币的最小单位）；负数与 0 由调用方按业务判断
    /// （这里只负责"能不能读成一个金额"）。
    /// </para>
    /// </remarks>
    public static bool TryParseYuan(string? text, out long cents)
    {
        cents = 0;

        var trimmed = text?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // 手输时可能出现全角数字，先折成半角再判断
        var normalized = trimmed
            .Replace('０', '0').Replace('１', '1').Replace('２', '2').Replace('３', '3').Replace('４', '4')
            .Replace('５', '5').Replace('６', '6').Replace('７', '7').Replace('８', '8').Replace('９', '9')
            .Replace('．', '.');

        if (!decimal.TryParse(
                normalized,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var yuan))
        {
            return false;
        }

        // 超过两位小数就是输错了（分是最小单位，第三位没法表示）
        if (decimal.Round(yuan, 2) != yuan)
        {
            return false;
        }

        cents = FromYuan(yuan);
        return true;
    }
}

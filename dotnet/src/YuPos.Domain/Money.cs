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
}

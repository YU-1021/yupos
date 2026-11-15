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

    /// <summary>
    /// 单笔金额上限（元）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要有上限</b>：没有上限时，`decimal` 解析成功的任意长数字都能进
    /// <see cref="FromYuan"/>，而 `decimal → long` 会抛 <c>OverflowException</c> ——
    /// 那不是 <c>DomainException</c>，界面接不住，会穿到全局兜底把整页重建
    /// （购物车和已选单一起丢）。扫码枪误扫一段长数字就能触发。
    /// 九万九对一套大排档的单据绰绰有余，超过就是输错或数据坏了。
    /// </remarks>
    public const decimal MaxYuan = 99999m;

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
    /// <exception cref="DomainValidationException">超出 ±<see cref="MaxYuan"/> 元（宁可报错，也不悄悄改钱）</exception>
    public static long FromYuan(decimal yuan)
    {
        if (!TryFromYuan(yuan, out var cents))
        {
            throw new DomainValidationException(
                $"金额 {yuan} 超出范围（最多 {MaxYuan} 元）");
        }

        return cents;
    }

    /// <summary>
    /// 元 → 分，**不抛异常**的版本。
    /// </summary>
    /// <remarks>
    /// 供"用户输入"路径使用：范围不对就返回 false，由调用方给提示。
    /// 绝不在这里夹取或四舍五入到某个"看起来合理"的数 —— 钱不能靠猜。
    /// </remarks>
    public static bool TryFromYuan(decimal yuan, out long cents)
    {
        cents = 0;

        if (yuan < -MaxYuan || yuan > MaxYuan)
        {
            return false;
        }

        cents = (long)Math.Round(yuan * CentsPerYuan, MidpointRounding.AwayFromZero);
        return true;
    }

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

        // 范围统一在这里判：超出就返回 false，绝不进 FromYuan 抛 OverflowException
        return TryFromYuan(yuan, out cents);
    }
}

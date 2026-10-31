using YuPos.Domain.Entities;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>
/// 打印时间文本的取法。
/// </summary>
/// <remarks>
/// 旧版用 <c>slice(5, 16)</c> 把 <c>"2026-10-31 18:32:00"</c> 截成 <c>"10-31 18:32"</c> ——
/// 去掉年份、去掉秒。小票上不需要年份（谁会看错年份），但分钟必须有。
/// 这个截法要与旧版逐字符一致，否则逐字节比对过不了，实机上也会与老单子不同。
/// </remarks>
internal static class TimeText
{
    /// <summary>从 <c>yyyy-MM-dd HH:mm:ss</c> 取 <c>MM-dd HH:mm</c></summary>
    public static string Short(string? dateTime, string fallback)
    {
        var value = string.IsNullOrEmpty(dateTime) ? fallback : dateTime;
        if (value.Length <= 5)
        {
            return value;
        }

        var slice = value[5..];
        return slice.Length <= 11 ? slice : slice[..11];
    }
}

/// <summary>小票上的支付方式显示名。</summary>
internal static class PayMethodText
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal)
    {
        [PaymentMethod.Cash] = "现金",
        [PaymentMethod.WxMicropay] = "微信付款码",

        // 历史单据里可能还有已移除的「静态码-人工确认」，给个可读名字，不要露出裸英文
        [PaymentMethod.LegacyWxStaticManual] = "微信扫码（人工确认）"
    };

    public static string Of(string? method) =>
        string.IsNullOrEmpty(method) ? string.Empty : Map.GetValueOrDefault(method, method);
}

namespace YuPos.Domain.Payments;

/// <summary>
/// 顾客付款码的校验与脱敏。
/// </summary>
/// <remarks>
/// <para>
/// 收银员用扫码枪扫顾客手机上的付款码，得到的是 18 位数字。
/// 校验放在领域层而不是界面：界面校验只是为了提示，真正的门禁必须在这里，
/// 否则将来的平板端或脚本入口会绕过。
/// </para>
/// <para>
/// <b>脱敏是硬要求</b>：付款码等同于一次性支付凭证，落库只允许存后 4 位。
/// </para>
/// </remarks>
public static class AuthCode
{
    /// <summary>付款码长度</summary>
    public const int Length = 18;

    /// <summary>微信付款码的前两位约定区间：10~15</summary>
    private const int PrefixMin = 10;

    private const int PrefixMax = 15;

    /// <summary>
    /// 校验付款码。
    /// </summary>
    /// <param name="value">扫码枪读到的原始字符串</param>
    /// <param name="normalized">规范化后的付款码（校验通过时）</param>
    /// <param name="message">校验失败的原因（可直接展示给收银员）</param>
    public static bool TryNormalize(string? value, out string normalized, out string message)
    {
        normalized = string.Empty;
        message = string.Empty;

        var text = value?.Trim() ?? string.Empty;

        if (text.Length != Length || !text.All(char.IsAsciiDigit))
        {
            message = $"付款码应为 {Length} 位数字，请重新扫描";
            return false;
        }

        var prefix = int.Parse(text[..2], System.Globalization.CultureInfo.InvariantCulture);
        if (prefix is < PrefixMin or > PrefixMax)
        {
            message = "这不是微信付款码，请确认顾客出示的条码";
            return false;
        }

        normalized = text;
        return true;
    }

    /// <summary>校验付款码，失败时抛 <see cref="DomainValidationException"/></summary>
    public static string RequireNormalize(string? value)
    {
        if (!TryNormalize(value, out var normalized, out var message))
        {
            throw new DomainValidationException(message);
        }

        return normalized;
    }

    /// <summary>脱敏：只保留后 4 位。落库与日志一律用这个值</summary>
    public static string Mask(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
        {
            return string.Empty;
        }

        return text.Length <= 4
            ? new string('*', text.Length)
            : $"****{text[^4..]}";
    }
}

using System.Globalization;

namespace YuPos.Domain.Orders;

/// <summary>本地单号：<c>前缀 + yyyyMMdd + '-' + 4 位序号</c>，例如 <c>Y20261031-0007</c>。</summary>
/// <param name="Prefix">前缀，默认 <c>Y</c></param>
/// <param name="Date">营业日（含连字符）</param>
/// <param name="Seq">当日序号</param>
public readonly record struct OrderNoParts(string Prefix, string Date, int Seq);

/// <summary>
/// 单号的生成与解析。
/// </summary>
/// <remarks>
/// <para>
/// 单号同时作为微信 <c>out_trade_no</c>，所以要满足微信的字符限制（见 <see cref="ToOutTradeNo"/>）。
/// 之所以用"可读的规则化单号"而不是 UUID：现场需要照着单号口头核对与手工查找，
/// <c>Y20261031-0007</c> 比一串十六进制好念得多。
/// </para>
/// <para>
/// 序号由调用方从数据库取"当日已用序号 + 1"（见 <c>order_seq</c> 表），
/// 本类只负责拼装与解析，不做并发控制。
/// </para>
/// </remarks>
public static class OrderNumber
{
    public const string DefaultPrefix = "Y";

    /// <summary>序号位数（不足补零）</summary>
    public const int SeqDigits = 4;

    /// <summary>生成单号</summary>
    /// <param name="date">营业日，<c>yyyy-MM-dd</c>（连字符会被去掉）</param>
    /// <param name="seq">当日序号，从 1 开始；小于 1 会按 1 处理</param>
    /// <param name="prefix">前缀，默认 <c>Y</c></param>
    public static string Build(string date, int seq, string prefix = DefaultPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(date);

        var safeSeq = Math.Max(1, seq);
        var compact = date.Replace("-", string.Empty, StringComparison.Ordinal);
        return $"{prefix}{compact}-{safeSeq.ToString($"D{SeqDigits}", CultureInfo.InvariantCulture)}";
    }

    /// <summary>解析单号；格式不符返回 null（不抛异常：调用方常用于"猜"输入的是不是单号）</summary>
    public static OrderNoParts? Parse(string? orderNo)
    {
        if (string.IsNullOrWhiteSpace(orderNo))
        {
            return null;
        }

        var text = orderNo.Trim();

        // 前缀只能是字母（可以为空），随后 8 位日期、一个连字符、1~6 位序号
        var dash = text.LastIndexOf('-');
        if (dash <= 0 || dash == text.Length - 1)
        {
            return null;
        }

        var head = text[..dash];
        var seqText = text[(dash + 1)..];

        if (seqText.Length is < 1 or > 6 || !seqText.All(char.IsAsciiDigit))
        {
            return null;
        }

        var prefixLength = 0;
        while (prefixLength < head.Length && char.IsAsciiLetter(head[prefixLength]))
        {
            prefixLength++;
        }

        var digits = head[prefixLength..];
        if (digits.Length != 8 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        if (!int.TryParse(seqText, NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
        {
            return null;
        }

        var date = $"{digits[..4]}-{digits[4..6]}-{digits[6..8]}";
        return new OrderNoParts(head[..prefixLength], date, seq);
    }

    /// <summary>
    /// 转成微信 <c>out_trade_no</c>：只保留字母数字与 <c>_-|*</c>，并截到 32 位。
    /// </summary>
    public static string ToOutTradeNo(string? orderNo)
    {
        if (string.IsNullOrEmpty(orderNo))
        {
            return string.Empty;
        }

        var buffer = new System.Text.StringBuilder(orderNo.Length);
        foreach (var ch in orderNo)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '|' or '*')
            {
                buffer.Append(ch);
            }
        }

        return buffer.Length <= 32 ? buffer.ToString() : buffer.ToString(0, 32);
    }
}

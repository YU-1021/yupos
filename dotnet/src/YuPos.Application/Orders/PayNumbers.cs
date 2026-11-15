using System.Security.Cryptography;
using YuPos.Domain;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Orders;

/// <summary>
/// 本地支付流水号 <c>pay_no</c> 的生成。
///
/// <para>
/// 格式与旧版一致：<c>P</c> + <c>yyyyMMdd</c> + 6 位随机大写 base36。
/// 例：<c>P20261031K7QW2M</c>。
/// </para>
///
/// <para>
/// <b>为什么用随机后缀而不是流水号</b>：旧版就是这么做的，且它是 UNIQUE 列 ——
/// 若改成"当天最大号 + 1"，并发收款或补录时会撞号，
/// 而撞号发生在收款路径上，后果是"钱收了但流水写不进去"。
/// 随机后缀的碰撞概率极低，再加上一次存在性检查就够稳。
/// </para>
///
/// <para>
/// 随机性来自 <see cref="RandomNumberGenerator"/>：支付流水号属于凭据，
/// 不该用可预测的伪随机（<c>Random</c>）生成。
/// </para>
/// </summary>
public static class PayNumbers
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const int SuffixLength = 6;
    private const int MaxAttempts = 8;

    /// <summary>生成一个当天内不重复的流水号</summary>
    /// <param name="bizDate">营业日（切点之前的凌晨算前一天，见 <see cref="BizCalendar"/>）</param>
    /// <param name="exists">检查某流水号是否已存在（由调用方给出，便于走仓储）</param>
    /// <param name="cutHour">营业日切点小时；0~23 之外回落默认值</param>
    public static string Next(DateTime bizDate, Func<string, bool> exists, int cutHour = BizCalendar.DefaultCutHour)
    {
        ArgumentNullException.ThrowIfNull(exists);

        var prefix = $"P{BizCalendar.ToCompactDate(bizDate, cutHour)}";

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var candidate = prefix + RandomSuffix();
            if (!exists(candidate))
            {
                return candidate;
            }
        }

        // 连续撞号几乎不可能（同一天要撞 8 次），真发生了说明 exists 有问题，
        // 这里明确报错而不是返回一个必然重复的值去触发数据库约束
        throw new DomainStateException("支付流水号生成失败，请重试");
    }

    private static string RandomSuffix()
    {
        Span<byte> bytes = stackalloc byte[SuffixLength];
        RandomNumberGenerator.Fill(bytes);

        Span<char> chars = stackalloc char[SuffixLength];
        for (var i = 0; i < SuffixLength; i++)
        {
            chars[i] = Alphabet[bytes[i] % Alphabet.Length];
        }

        return new string(chars);
    }

    /// <summary>流水号是否形如本系统生成的格式（用于校验与排查）</summary>
    public static bool IsWellFormed(string? payNo) =>
        payNo is { Length: 15 } &&
        payNo[0] == 'P' &&
        payNo.AsSpan(1, 8).ToString().All(char.IsAsciiDigit) &&
        payNo.AsSpan(9).ToString().All(c => Alphabet.Contains(c, StringComparison.Ordinal));
}

using System.Security.Cryptography;
using System.Text;

namespace YuPos.Data.Security;

/// <summary>
/// 操作员口令的哈希与校验。
///
/// <para>
/// <b>存储格式与旧版完全一致</b>：<c>scrypt$&lt;saltHex&gt;$&lt;hashHex&gt;</c>
/// （N=16384, r=8, p=1, dkLen=32）。
/// 一致是必须的 —— 新旧两版共用同一个数据库文件，
/// 旧版设的口令新版要能校验，反之亦然。
/// </para>
///
/// <para>
/// 口令用 <b>scrypt</b> 而不是明文或简单散列：旧版参考工程把口令明文入库，本项目不沿用。
/// scrypt 是内存硬的，比 SHA 系列更能抗离线爆破。
/// </para>
///
/// <para><b>比较必须定时安全</b>：普通字符串比较会在第一个不同字节就返回，
/// 攻击者能据此逐字节猜出口令。用 <see cref="CryptographicOperations.FixedTimeEquals"/>。</para>
/// </summary>
public static class PasswordHasher
{
    /// <summary>旧版的算法标识</summary>
    public const string Scheme = "scrypt";

    private const int SaltBytes = 16;
    private const int KeyLength = 32;

    // 与旧版 src/main/util/password.js 完全一致的参数
    private const int N = 16384;
    private const int R = 8;
    private const int P = 1;

    /// <summary>是否已设置口令（空值表示未设置，可一键登录）</summary>
    public static bool HasPassword(string? stored) =>
        !string.IsNullOrEmpty(stored) && stored.StartsWith($"{Scheme}$", StringComparison.Ordinal);

    /// <summary>
    /// 生成口令哈希（格式与旧版一致）。
    /// </summary>
    /// <returns>
    /// <b>空口令返回 <c>null</c>（表示"免口令"，可一键登录）</b>。
    /// 不要给空串算哈希 —— 那样 <see cref="HasPassword"/> 会返回 true，
    /// 登录页就会要求一个<b>根本没设过的口令</b>，人就进不去了。
    /// 用空白字符当口令也按"免口令"处理：收银机上输一个空格不会有任何提示，
    /// 事后谁也想不到口令是个空格。
    /// </returns>
    public static string? Hash(string? plain)
    {
        if (string.IsNullOrWhiteSpace(plain))
        {
            return null;
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var password = Encoding.UTF8.GetBytes(plain);
        var hash = Scrypt.DeriveKey(password, salt, N, R, P, KeyLength);

        return $"{Scheme}${Convert.ToHexString(salt).ToLowerInvariant()}${Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    /// <summary>
    /// 校验口令。
    /// </summary>
    /// <returns>哈希格式不对或口令不符都返回 false（不抛异常：调用方是登录流程，不该因为脏数据崩）</returns>
    public static bool Verify(string? plain, string? stored)
    {
        if (!HasPassword(stored))
        {
            return false;
        }

        var parts = stored!.Split('$');
        if (parts.Length != 3)
        {
            return false;
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromHexString(parts[1]);
            expected = Convert.FromHexString(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expected.Length == 0)
        {
            return false;
        }

        var password = Encoding.UTF8.GetBytes(plain ?? string.Empty);

        // 以存储的长度为准派生（旧版也是这么做的），这样将来加长哈希仍能校验旧口令
        var actual = Scrypt.DeriveKey(password, salt, N, R, P, expected.Length);

        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}

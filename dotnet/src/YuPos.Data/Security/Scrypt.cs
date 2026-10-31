using System.Buffers.Binary;
using System.Security.Cryptography;

namespace YuPos.Data.Security;

/// <summary>
/// scrypt 口令派生（RFC 7914）。
///
/// <para>
/// <b>为什么需要自己实现</b>：.NET 10 没有内置 scrypt（只有 PBKDF2）。
/// 而旧版用 <c>crypto.scryptSync</c> 存了口令哈希，
/// 本项目必须能校验同一批哈希 —— 否则升级后带口令的操作员就登不进来。
/// </para>
///
/// <para>
/// <b>自己写密码学代码是有风险的，所以这里靠"交叉验证"而不是"看着对"</b>：
/// 单元测试用 Node 的 <c>crypto.scryptSync</c> 生成向量，断言本实现逐字节复现。
/// 这个做法确实抓到过一个真实 bug —— BlockMix 里漏了"把 Salsa 输出回写成 X"，
/// 结果每一步都在拿旧状态继续，产生一串"看似合理、实则全错"的字节。
/// </para>
///
/// <para>
/// <b>性能取舍</b>：热路径（一次派生要跑几十万次 Salsa 核心）全部按 <b>32 位字</b>处理，
/// 不在内层循环里做字节↔字转换。早期版本按 <c>byte[]</c> 写，
/// 一次派生要 1.7 秒（旧版 Node 约 0.1 秒），登录得等近两秒；
/// 改成字操作后回到同一量级。
/// </para>
///
/// <para>
/// 内存开销 <c>N × 128 × r</c> 字节是 scrypt「内存硬」的代价，不能省
/// （省了就不抗离线爆破了）。
/// </para>
///
/// <para>
/// 本类只做**派生与校验**，不生成盐、不产生随机数 ——
/// 随机性交给 <see cref="RandomNumberGenerator"/>，避免自己碰随机源。
/// </para>
/// </summary>
public static class Scrypt
{
    private const int BlockBytes = 64;
    private const int BlockWords = BlockBytes / 4;
    private const int SalsaWords = 16;

    /// <summary>
    /// 派生密钥。
    /// </summary>
    /// <param name="password">口令</param>
    /// <param name="salt">盐</param>
    /// <param name="n">CPU/内存代价，必须是大于 1 的 2 的幂</param>
    /// <param name="r">块大小因子</param>
    /// <param name="p">并行度因子</param>
    /// <param name="dkLen">输出长度（字节）</param>
    public static byte[] DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int n,
        int r,
        int p,
        int dkLen)
    {
        if (n <= 1 || (n & (n - 1)) != 0)
        {
            throw new ArgumentException("N 必须是大于 1 的 2 的幂", nameof(n));
        }

        if (r <= 0 || p <= 0)
        {
            throw new ArgumentException("r 与 p 必须为正数");
        }

        if (dkLen <= 0)
        {
            throw new ArgumentException("输出长度必须为正数", nameof(dkLen));
        }

        // 参数规模校验，避免误配置把机器内存吃光（旧版给的 maxmem 是 64MB）
        const long maxMemoryBytes = 256L * 1024 * 1024;
        var required = 128L * r * n;
        if (required > maxMemoryBytes)
        {
            throw new ArgumentException($"scrypt 参数过大，需要约 {required / 1024 / 1024}MB 内存");
        }

        var blockBytes = 128 * r;
        var blockWords = blockBytes / 4;

        // 1) B = PBKDF2-HMAC-SHA256(password, salt, 1, p * 128 * r)
        var b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * blockBytes);

        // 2) 每块做 ROMix
        var a = new uint[blockWords];
        var c = new uint[blockWords];

        for (var i = 0; i < p; i++)
        {
            var offset = i * blockBytes;
            var span = b.AsSpan(offset, blockBytes);

            for (var w = 0; w < blockWords; w++)
            {
                a[w] = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(w * 4, 4));
            }

            var result = RorMix(a, c, n, r);

            for (var w = 0; w < blockWords; w++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(w * 4, 4), result[w]);
            }
        }

        // 3) DK = PBKDF2-HMAC-SHA256(password, B, 1, dkLen)
        return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, dkLen);
    }

    /// <summary>
    /// ROMix：先填一张 N 个块的表（内存硬），再按表里的伪随机位置做异或 ——
    /// 这是 scrypt 抗 ASIC 的核心（内存访问顺序依赖前一步结果，无法预计算）。
    /// </summary>
    /// <returns>
    /// 装着结果的缓冲。因为循环里交换的是**局部引用**，结果不一定落在传入的 <paramref name="x"/> 上，
    /// 所以必须把返回值交回调用方，否则会写到一半就丢结果。
    /// </returns>
    private static uint[] RorMix(uint[] x, uint[] y, int n, int r)
    {
        var words = x.Length;
        var v = new uint[(long)n * words];

        for (var i = 0; i < n; i++)
        {
            Array.Copy(x, 0, v, (long)i * words, words);
            BlockMix(x, y, r);
            (x, y) = (y, x);
        }

        for (var i = 0; i < n; i++)
        {
            // j = Integerify(X) mod N：取 X 最后一个 64 字节块的首字（小端）
            var j = (int)(x[words - SalsaWords] & (uint)(n - 1));
            var vj = (long)j * words;

            for (var w = 0; w < words; w++)
            {
                x[w] ^= v[vj + w];
            }

            BlockMix(x, y, r);
            (x, y) = (y, x);
        }

        return x;
    }

    /// <summary>
    /// BlockMix：2r 个 64 字节块，逐个与前一块的 Salsa 输出异或，
    /// 最后按"偶块在前、奇块在后"重排（RFC 7914 的规定，不能省）。
    /// </summary>
    private static void BlockMix(uint[] input, uint[] output, int r)
    {
        var blocks = 2 * r;
        var half = r * SalsaWords;

        Span<uint> x = stackalloc uint[SalsaWords];
        Span<uint> tmp = stackalloc uint[SalsaWords];

        // X = B[2r-1]
        input.AsSpan((blocks - 1) * SalsaWords, SalsaWords).CopyTo(x);

        for (var i = 0; i < blocks; i++)
        {
            var bi = i * SalsaWords;
            for (var k = 0; k < SalsaWords; k++)
            {
                x[k] ^= input[bi + k];
            }

            Salsa208(x, tmp);

            // X = Salsa20/8(X xor B[i])：**必须把结果回写成 X** 才能进入下一轮。
            // 漏掉这一步会让每一步都在拿"异或后、未过 Salsa"的旧状态继续，
            // 结果是一串看似合理、实则完全错误的字节 ——
            // 这个 bug 就是靠与旧版逐字节比对抓出来的（RFC 向量也不符）。
            tmp.CopyTo(x);

            // 偶块写前半、奇块写后半
            var target = (i / 2) * SalsaWords + (i % 2 == 1 ? half : 0);
            tmp.CopyTo(output.AsSpan(target, SalsaWords));
        }
    }

    /// <summary>
    /// Salsa20/8 核心：8 轮（4 次双轮），最后与原值相加。
    /// </summary>
    private static void Salsa208(ReadOnlySpan<uint> input, Span<uint> output)
    {
        Span<uint> x = stackalloc uint[SalsaWords];
        input.CopyTo(x);

        for (var i = 0; i < 4; i++)
        {
            // 列轮
            x[4] ^= Rotl(x[0] + x[12], 7);
            x[8] ^= Rotl(x[4] + x[0], 9);
            x[12] ^= Rotl(x[8] + x[4], 13);
            x[0] ^= Rotl(x[12] + x[8], 18);
            x[9] ^= Rotl(x[5] + x[1], 7);
            x[13] ^= Rotl(x[9] + x[5], 9);
            x[1] ^= Rotl(x[13] + x[9], 13);
            x[5] ^= Rotl(x[1] + x[13], 18);
            x[14] ^= Rotl(x[10] + x[6], 7);
            x[2] ^= Rotl(x[14] + x[10], 9);
            x[6] ^= Rotl(x[2] + x[14], 13);
            x[10] ^= Rotl(x[6] + x[2], 18);
            x[3] ^= Rotl(x[15] + x[11], 7);
            x[7] ^= Rotl(x[3] + x[15], 9);
            x[11] ^= Rotl(x[7] + x[3], 13);
            x[15] ^= Rotl(x[11] + x[7], 18);

            // 行轮
            x[1] ^= Rotl(x[0] + x[3], 7);
            x[2] ^= Rotl(x[1] + x[0], 9);
            x[3] ^= Rotl(x[2] + x[1], 13);
            x[0] ^= Rotl(x[3] + x[2], 18);
            x[6] ^= Rotl(x[5] + x[4], 7);
            x[7] ^= Rotl(x[6] + x[5], 9);
            x[4] ^= Rotl(x[7] + x[6], 13);
            x[5] ^= Rotl(x[4] + x[7], 18);
            x[11] ^= Rotl(x[10] + x[9], 7);
            x[8] ^= Rotl(x[11] + x[10], 9);
            x[9] ^= Rotl(x[8] + x[11], 13);
            x[10] ^= Rotl(x[9] + x[8], 18);
            x[12] ^= Rotl(x[15] + x[14], 7);
            x[13] ^= Rotl(x[12] + x[15], 9);
            x[14] ^= Rotl(x[13] + x[12], 13);
            x[15] ^= Rotl(x[14] + x[13], 18);
        }

        for (var i = 0; i < SalsaWords; i++)
        {
            output[i] = x[i] + input[i];
        }
    }

    private static uint Rotl(uint value, int count) => (value << count) | (value >> (32 - count));
}

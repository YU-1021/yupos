using System.Text;
using System.Text.Json;
using YuPos.Data.Security;
using YuPos.Tests.Schema;

namespace YuPos.Tests.Security;

/// <summary>
/// scrypt 实现的**交叉验证**。
///
/// <para>
/// .NET 10 没有内置 scrypt，本项目按 RFC 7914 自己实现了一份。
/// 自己写密码学代码不能靠"看着对"，所以这里用旧版（Node 的 <c>crypto.scryptSync</c>）
/// 生成的向量逐条比对 —— 对齐了参考实现，才算证明"新旧两版能校验同一批口令"。
/// </para>
///
/// <para>
/// 向量由 <c>scripts/make-password-vectors.mjs</c> 生成（固定盐，可复现）。
/// 覆盖空口令、纯 ASCII、中文、长口令、特殊字符，以及"哈希长度不同"的情况。
/// </para>
/// </summary>
public class ScryptCrossVerificationTests
{
    private static readonly (string Plain, string SaltHex, string HashHex, string Stored)[] Vectors = LoadVectors();

    /// <summary>
    /// 校验结果缓存。
    /// </summary>
    /// <remarks>
    /// scrypt 是计算密集的：Debug 构建下一次派生约 0.8 秒（Release 约 0.1 秒，
    /// 与旧版 Node 同量级）。多组用例会重复校验同一批 (口令, 哈希)，
    /// 不缓存的话整个套件要多花几十秒。缓存键含两个输入，不影响正确性。
    /// </remarks>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string? Plain, string? Stored), bool> VerifyCache = new();

    private static bool Verify(string? plain, string? stored) =>
        VerifyCache.GetOrAdd((plain, stored), key => PasswordHasher.Verify(key.Plain, key.Stored));
    private static (string, string, string, string)[] LoadVectors()
    {
        var path = Path.Combine(FixturePaths.FixturesDir, "password-vectors.json");
        Assert.True(File.Exists(path), $"口令向量不存在：{path}。请先运行 node scripts/make-password-vectors.mjs");

        using var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        return document.RootElement.GetProperty("cases")
            .EnumerateArray()
            .Select(c => (
                c.GetProperty("plain").GetString()!,
                c.GetProperty("saltHex").GetString()!,
                c.GetProperty("hashHex").GetString()!,
                c.GetProperty("stored").GetString()!))
            .ToArray();
    }

    [Fact]
    public void 向量文件应覆盖多种口令()
    {
        Assert.True(Vectors.Length >= 6, $"向量太少（{Vectors.Length} 条），不足以证明实现正确");
    }

    /// <summary>核心断言：同一口令 + 同一盐，本实现必须逐字节复现旧版的结果。</summary>
    [Fact]
    public void 派生结果必须与旧版逐字节一致()
    {
        var problems = new List<string>();

        foreach (var (plain, saltHex, hashHex, _) in Vectors)
        {
            var salt = Convert.FromHexString(saltHex);
            var expected = Convert.FromHexString(hashHex);
            var actual = Scrypt.DeriveKey(
                Encoding.UTF8.GetBytes(plain),
                salt,
                n: 16384,
                r: 8,
                p: 1,
                dkLen: expected.Length);

            var actualHex = Convert.ToHexString(actual).ToLowerInvariant();
            if (actualHex != hashHex)
            {
                problems.Add($"口令 {JsonSerializer.Serialize(plain)}：期望 {hashHex}，实际 {actualHex}");
            }
        }

        Assert.True(problems.Count == 0, $"scrypt 实现与旧版不一致：\n  {string.Join("\n  ", problems)}");
    }

    [Fact]
    public void 能校验旧版存下来的口令哈希()
    {
        foreach (var (plain, _, _, stored) in Vectors)
        {
            Assert.True(Verify(plain, stored), $"口令 {JsonSerializer.Serialize(plain)} 应校验通过");
        }
    }

    [Fact]
    public void 错误口令必须被拒绝()
    {
        foreach (var (plain, _, _, stored) in Vectors)
        {
            // 取一个与向量口令**字节不同**的值；
            // 注意向量里有一条 plain 就是空串，那种情况下空口令本来就是对的
            var wrong = plain.Length == 0 ? "x" : $"{plain}!" ;
            if (wrong == plain)
            {
                wrong = "另一个错误口令";
            }

            Assert.False(Verify(wrong, stored), $"口令 {JsonSerializer.Serialize(wrong)} 不该通过");
        }
    }

    /// <summary>
    /// <c>null</c> 与 <c>""</c> 视为同一口令。
    /// </summary>
    /// <remarks>
    /// 与旧版一致：旧版是 <c>String(plain ?? '')</c>，null 与空串走同一条路。
    /// 所以对"口令为空"的哈希来说，传 null 也能通过 —— 这是**正确行为**，
    /// 不是漏洞；真正要守住的是"非空口令的哈希不能被空口令通过"。
    /// </remarks>
    [Fact]
    public void null与空串等价且只对空口令哈希有效()
    {
        foreach (var (plain, _, _, stored) in Vectors)
        {
            var expected = plain.Length == 0;

            Assert.Equal(expected, Verify(string.Empty, stored));
            Assert.Equal(expected, Verify(null, stored));
        }
    }

    /// <summary>口令区分大小写（scrypt 按字节派生，不该被上层做任何"友好化"处理）。</summary>
    [Fact]
    public void 口令区分大小写()
    {
        var stored = PasswordHasher.Hash("Cashier");

        Assert.True(Verify("Cashier", stored));
        Assert.False(Verify("cashier", stored));
        Assert.False(Verify("CASHIER", stored));
    }

    [Fact]
    public void 新生成的口令能自我校验()
    {
        foreach (var plain in new[] { "1", "1234", "老板口令", "a b c !@#" })
        {
            var stored = PasswordHasher.Hash(plain);

            Assert.NotNull(stored);
            Assert.StartsWith("scrypt$", stored, StringComparison.Ordinal);
            Assert.True(Verify(plain, stored), $"口令 {JsonSerializer.Serialize(plain)} 应校验通过");
            Assert.False(Verify($"{plain}x", stored));
        }
    }

    /// <summary>
    /// **空口令不产生哈希，而是返回 null（表示"免口令"）**。
    /// </summary>
    /// <remarks>
    /// 早先这里给空串也算了一个哈希，后果很隐蔽：
    /// <c>HasPassword</c> 会返回 true，登录页于是要求一个<b>根本没设过的口令</b>，
    /// 人就被挡在门外了。空白字符同理（收银机上输一个空格不会有任何提示）。
    /// </remarks>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void 空口令返回null表示免口令(string plain)
    {
        Assert.Null(PasswordHasher.Hash(plain));
        Assert.False(PasswordHasher.HasPassword(PasswordHasher.Hash(plain)));
    }

    /// <summary>同样的口令每次哈希都不同（盐是随机的），但都能校验通过。</summary>
    [Fact]
    public void 相同口令的两次哈希不相同()
    {
        var a = PasswordHasher.Hash("1234");
        var b = PasswordHasher.Hash("1234");

        Assert.NotEqual(a, b);
        Assert.True(Verify("1234", a));
        Assert.True(Verify("1234", b));
    }

    [Fact]
    public void 哈希格式为三段且盐与哈希都是十六进制()
    {
        // Hash 现在会为空口令返回 null，所以这里断言"有口令时一定有值"
        var stored = PasswordHasher.Hash("1234");
        Assert.NotNull(stored);

        var parts = stored.Split('$');

        Assert.Equal(3, parts.Length);
        Assert.Equal("scrypt", parts[0]);
        Assert.Equal(16, Convert.FromHexString(parts[1]).Length);
        Assert.Equal(32, Convert.FromHexString(parts[2]).Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-text-password")]
    [InlineData("scrypt$")]
    [InlineData("scrypt$abc")]
    [InlineData("scrypt$zz$zz")]          // 不是合法十六进制
    [InlineData("md5$aa$bb")]             // 别的算法
    [InlineData("scrypt$$")]
    public void 脏数据不抛异常只返回不通过(string? stored)
    {
        // 登录流程不该因为库里有一行脏数据就崩
        Assert.False(Verify("1234", stored));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("scrypt$aa$bb", true)]
    [InlineData("plain", false)]
    public void 是否已设置口令(string? stored, bool expected)
    {
        Assert.Equal(expected, PasswordHasher.HasPassword(stored));
    }

    /// <summary>参数校验：N 必须是 2 的幂，且参数过大要拒绝而不是把内存吃光。</summary>
    [Fact]
    public void 非法参数被拒绝()
    {
        var salt = new byte[16];

        Assert.Throws<ArgumentException>(() => Scrypt.DeriveKey([1], salt, n: 1000, r: 8, p: 1, dkLen: 32));
        Assert.Throws<ArgumentException>(() => Scrypt.DeriveKey([1], salt, n: 16384, r: 0, p: 1, dkLen: 32));
        Assert.Throws<ArgumentException>(() => Scrypt.DeriveKey([1], salt, n: 16384, r: 8, p: 0, dkLen: 32));
        Assert.Throws<ArgumentException>(() => Scrypt.DeriveKey([1], salt, n: 16384, r: 8, p: 1, dkLen: 0));
        Assert.Throws<ArgumentException>(() => Scrypt.DeriveKey([1], salt, n: 1 << 22, r: 16, p: 1, dkLen: 32));
    }
}

using YuPos.Data.Security;
using YuPos.Data.Settings;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Settings;

/// <summary>
/// 设置项的**落盘往返**（审计 S7）：存进去的必须能读回来。
/// </summary>
/// <remarks>
/// <para>
/// 这组用例守的是一个"看起来有保护、其实没有"的洞：登录口令哈希原来既没写进
/// <c>settings</c> 段、也没从里面读回来，于是
/// <b>设了口令 → 重启 → HasPassword 为 false → 免口令直接进</b>，
/// 而设置页还回一句"已设置口令：下次启动需要输入口令"。
/// </para>
/// <para>
/// 同类"哑开关"还有打印的 <c>verifyDelivery</c> / <c>verifyTimeoutMs</c>
/// （K2 加的两个键同样漏了读写），一并在这里钉住。
/// </para>
/// <para>
/// 反向验证点：删掉 <c>SettingsStore.Parse/Apply</c> 里的 <c>loginPasswordHash</c>，
/// <see cref="设了口令重启后仍然要口令"/> 必红。
/// </para>
/// </remarks>
public class SettingsRoundTripTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cfg-" + Guid.NewGuid().ToString("N"));

    public SettingsRoundTripTests() => Directory.CreateDirectory(_dir);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1012:Abstract types should not have public constructors",
        Justification = "测试夹具：临时目录删不掉不该让测试失败。")]
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 删不掉就留着，测试结果不受影响
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 设了口令重启后仍然要口令()
    {
        var settings = new AppSettings().Normalize();
        settings.App.LoginPasswordHash = PasswordHasher.Hash("1234")!;

        // 存 → 模拟"重启"（重新从文件读）
        SettingsStore.SaveTo(_dir, settings);
        var reloaded = SettingsStore.LoadFrom(_dir);

        Assert.True(PasswordHasher.HasPassword(reloaded.App.LoginPasswordHash));
        Assert.True(PasswordHasher.Verify("1234", reloaded.App.LoginPasswordHash));
        Assert.False(PasswordHasher.Verify("0000", reloaded.App.LoginPasswordHash));
    }

    [Fact]
    public void 没设口令时读回来还是空()
    {
        SettingsStore.SaveTo(_dir, new AppSettings().Normalize());

        var reloaded = SettingsStore.LoadFrom(_dir);

        Assert.False(PasswordHasher.HasPassword(reloaded.App.LoginPasswordHash));
    }

    [Fact]
    public void 送达确认设置能往返()
    {
        var settings = new AppSettings().Normalize();
        settings.Printer.VerifyDelivery = false;
        settings.Printer.VerifyTimeoutMs = 800;

        SettingsStore.SaveTo(_dir, settings);
        var reloaded = SettingsStore.LoadFrom(_dir);

        Assert.False(reloaded.Printer.VerifyDelivery);
        Assert.Equal(800, reloaded.Printer.VerifyTimeoutMs);
    }

    /// <summary>手改配置填了越界值时，归一化会把它夹回合理区间。</summary>
    [Fact]
    public void 越界的确认超时会被夹回来()
    {
        var settings = new AppSettings().Normalize();
        settings.Printer.VerifyTimeoutMs = 999999;

        SettingsStore.SaveTo(_dir, settings);
        var reloaded = SettingsStore.LoadFrom(_dir);

        Assert.Equal(10000, reloaded.Printer.VerifyTimeoutMs);
    }
}

using YuPos.Data.Files;
using YuPos.Data.Settings;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Settings;

/// <summary>
/// 店铺设置落在 <c>app-config.json</c> 的 <c>settings</c> 段。
/// </summary>
/// <remarks>
/// <para><b>为什么要单独守"存设置不抹桌台"</b>：这两个东西现在住同一个文件。
/// 存一次设置就把整份文件覆盖掉，店主的桌台/操作员/打印机就全没了 ——
/// 那是最容易写出来、又最晚才被发现的一类数据丢失。</para>
/// </remarks>
public class SettingsInConfigFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-settings-{Guid.NewGuid():N}");

    public SettingsInConfigFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 保存设置不会抹掉桌台操作员打印机()
    {
        // 先有一份完整配置（默认 16 桌 + 收银员）
        AppConfigFile.Save(_dir, AppConfigFile.DefaultDocument(), "20261115-100000");

        var settings = new AppSettings();
        settings.App.ShopName = "阿强夜宵";
        settings.Receipt.Title = "阿强夜宵小票";

        SettingsStore.SaveTo(_dir, settings);

        var onDisk = AppConfigFile.Parse(File.ReadAllText(AppConfigFile.PathIn(_dir)));

        // 设置生效
        Assert.Equal("阿强夜宵", onDisk.Settings.App.ShopName);
        Assert.Equal("阿强夜宵小票", onDisk.Settings.Receipt.Title);

        // 桌台/操作员一个都没少
        Assert.Equal(16, onDisk.Tables.Count);
        Assert.Single(onDisk.Operators);
    }

    [Fact]
    public void 存进去的设置能原样读回来()
    {
        AppConfigFile.Save(_dir, AppConfigFile.DefaultDocument(), "20261115-100000");

        var settings = new AppSettings();
        settings.App.ShopName = "外摆档";
        settings.App.MachineNo = "07";
        settings.Kitchen.PaperCols = 48;

        SettingsStore.SaveTo(_dir, settings);

        var loaded = SettingsStore.LoadFrom(_dir);

        Assert.Equal("外摆档", loaded.App.ShopName);
        Assert.Equal("07", loaded.App.MachineNo);
        Assert.Equal(48, loaded.Kitchen.PaperCols);
    }

    [Fact]
    public void 配置目录里没有设置段时给出默认值而不是抛错()
    {
        // 只有桌台、没有 settings 段（老文件升级上来的中间状态）
        AppConfigFile.Save(_dir, AppConfigFile.DefaultDocument(), "20261115-100000");

        var json = File.ReadAllText(AppConfigFile.PathIn(_dir))
            .Replace("\"settings\":", "\"unusedSettings\":", StringComparison.Ordinal);
        File.WriteAllText(AppConfigFile.PathIn(_dir), json);

        var loaded = SettingsStore.LoadFrom(_dir);

        // 兜底到默认值（大排档 / 机器号 01），不因为缺一段就起不来
        Assert.Equal("大排档", loaded.App.ShopName);
    }
}

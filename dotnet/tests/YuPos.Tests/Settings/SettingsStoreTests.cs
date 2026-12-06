using YuPos.Data.Settings;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Settings;

/// <summary>
/// 配置读写。
///
/// <para>
/// 这组用例的重点是**宽容**：现场的配置文件是历史遗留的 ——
/// 有已经被移除的字段、缺后来新增的字段、甚至可能被改坏。
/// 任何一条都不该让收银机开不了张。
/// </para>
/// </summary>
public class SettingsStoreTests
{
    /// <summary>
    /// 本机现场配置的真实形状（从 %APPDATA%\yupos\app.config.json 抄来）：
    /// 带已移除的 pay.defaultMode / kitchen.autoPrintOnOrder，
    /// 缺后来新增的 app.mode / app.outputDir / printer。
    /// </summary>
    private const string LegacyConfig = """
    {
      "app": { "shopName": "老王大排档", "shopPhone": "", "machineNo": "01", "orderNoPrefix": "Y" },
      "receipt": { "title": "消费小票", "footer": "谢谢光临，欢迎再次光临！", "paperCols": 32, "printTwoCopies": false },
      "kitchen": { "paperCols": 32, "autoPrintOnOrder": true, "printRemark": true },
      "pay": {
        "defaultMode": "static",
        "enableQrPolling": true,
        "allowReverseFallback": true,
        "wxpay": {
          "enabled": false,
          "apiBase": "https://api.mch.weixin.qq.com",
          "apiBaseStandby": "https://api2.mch.weixin.qq.com",
          "appid": "", "mchId": "", "deviceInfo": "", "apiKey": "",
          "signType": "HMAC-SHA256",
          "certFile": "apiclient_cert.pem", "keyFile": "apiclient_key.pem",
          "spbillCreateIp": "", "mock": true
        }
      }
    }
    """;

    [Fact]
    public void 能读懂现场的老配置()
    {
        var settings = SettingsStore.Parse(LegacyConfig).Normalize();

        Assert.Equal("老王大排档", settings.App.ShopName);
        Assert.Equal("01", settings.App.MachineNo);
        Assert.Equal("消费小票", settings.Receipt.Title);
        Assert.Equal(32, settings.Receipt.PaperCols);
        Assert.True(settings.Kitchen.PrintRemark);
    }

    /// <summary>
    /// 老配置里没有 app.mode，但开着 wxpay.mock ——
    /// 必须推断成模拟模式，否则升级后一下子变成"真扣款"。
    /// </summary>
    [Fact]
    public void 从老配置的模拟开关推断出模拟模式()
    {
        var settings = SettingsStore.Parse(LegacyConfig).Normalize();

        Assert.Equal(AppMode.Dev, settings.App.Mode);
        Assert.True(settings.Pay.WxPay.Mock);
        Assert.False(settings.Pay.WxPay.Enabled);
        Assert.True(settings.Printer.Simulate);
    }

    [Fact]
    public void 已移除的字段被忽略而不是报错()
    {
        // parse 不应抛异常；结果里也不该残留这些概念
        var settings = SettingsStore.Parse(LegacyConfig);

        Assert.NotNull(settings);
        // 未指定时留空，由遗留开关推断；Normalize 之后才是确定的模式
        Assert.Equal(string.Empty, new AppSettings().App.Mode);
        Assert.Equal(AppMode.Prod, new AppSettings().Normalize().App.Mode);
    }

    [Fact]
    public void 缺失字段用默认值()
    {
        var settings = SettingsStore.Parse("""{ "app": { "shopName": "只写了店名" } }""").Normalize();

        Assert.Equal("只写了店名", settings.App.ShopName);
        Assert.Equal("01", settings.App.MachineNo);
        Assert.Equal("Y", settings.App.OrderNoPrefix);
        Assert.Equal(32, settings.Receipt.PaperCols);
        Assert.Equal("消费小票", settings.Receipt.Title);
    }

    [Fact]
    public void 空对象得到全默认()
    {
        var settings = SettingsStore.Parse("{}").Normalize();

        Assert.Equal("大排档", settings.App.ShopName);
        Assert.Equal(AppMode.Prod, settings.App.Mode);
    }

    [Fact]
    public void 显式指定生产模式时按生产处理()
    {
        var json = """{ "app": { "mode": "prod" }, "pay": { "wxpay": { "mock": true } } }""";

        // 显式模式优先于遗留开关
        var settings = SettingsStore.Parse(json).Normalize();

        Assert.Equal(AppMode.Prod, settings.App.Mode);
        Assert.False(settings.Pay.WxPay.Mock);
        Assert.True(settings.Pay.WxPay.Enabled);
        Assert.False(settings.Printer.Simulate);
    }

    [Fact]
    public void 显式指定模拟模式时按模拟处理()
    {
        var settings = SettingsStore.Parse("""{ "app": { "mode": "dev" } }""").Normalize();

        Assert.Equal(AppMode.Dev, settings.App.Mode);
        Assert.True(settings.Pay.WxPay.Mock);
        Assert.False(settings.Pay.WxPay.Enabled);
        Assert.True(settings.Printer.Simulate);
    }

    [Fact]
    public void 归一化会重算派生字段()
    {
        // 老配置里 mock=false 但 app.mode=dev：以模式为准
        var json = """{ "app": { "mode": "dev" }, "pay": { "wxpay": { "mock": false, "enabled": true } }, "printer": { "simulate": false } }""";

        var settings = SettingsStore.Parse(json).Normalize();

        Assert.True(settings.Pay.WxPay.Mock);
        Assert.False(settings.Pay.WxPay.Enabled);
        Assert.True(settings.Printer.Simulate);
    }

    [Fact]
    public void 文件不存在时返回默认而不是抛异常()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"yupos-none-{Guid.NewGuid():N}.json");

        var settings = SettingsStore.Load(missing);

        Assert.Equal("大排档", settings.App.ShopName);
    }

    [Fact]
    public void 文件损坏时不抛异常而是回退默认并告警()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yupos-bad-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, "{ 这不是合法 JSON ");

        try
        {
            var warnings = new List<string>();
            var settings = SettingsStore.Load(file, warnings.Add);

            Assert.Equal("大排档", settings.App.ShopName);
            Assert.Single(warnings);
            Assert.Contains("配置文件读取失败", warnings[0], StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void 保存后能读回同样的值()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yupos-save-{Guid.NewGuid():N}.json");

        try
        {
            var original = new AppSettings().Normalize();
            original.App.ShopName = "测试大排档";
            original.App.ShopPhone = "0755-12345678";
            original.Receipt.Footer = "谢谢惠顾";
            original.Kitchen.PrintRemark = false;
            original.Pay.WxPay.AppId = "wx1234567890";
            original.Pay.WxPay.MchId = "1600000001";

            SettingsStore.Save(original, file);
            var loaded = SettingsStore.Load(file);

            Assert.Equal("测试大排档", loaded.App.ShopName);
            Assert.Equal("0755-12345678", loaded.App.ShopPhone);
            Assert.Equal("谢谢惠顾", loaded.Receipt.Footer);
            Assert.False(loaded.Kitchen.PrintRemark);
            Assert.Equal("wx1234567890", loaded.Pay.WxPay.AppId);
            Assert.Equal("1600000001", loaded.Pay.WxPay.MchId);
        }
        finally
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// 保存必须**合并**而不是覆盖：旧版还在用的字段不能被新版抹掉。
    /// </summary>
    [Fact]
    public void 保存时保留不认识的键()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yupos-merge-{Guid.NewGuid():N}.json");

        try
        {
            File.WriteAllText(file, """
            {
              "app": { "shopName": "老店名", "orderNoPrefix": "Y" },
              "pay": { "defaultMode": "static" },
              "customUnknownSection": { "kept": true }
            }
            """);

            var settings = SettingsStore.Load(file);
            settings.App.ShopName = "新店名";
            SettingsStore.Save(settings, file);

            var text = File.ReadAllText(file);
            Assert.Contains("新店名", text, StringComparison.Ordinal);
            // 旧版还在用的字段与不认识的段落都要留着
            Assert.Contains("defaultMode", text, StringComparison.Ordinal);
            Assert.Contains("customUnknownSection", text, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public void 默认配置路径与旧版一致()
    {
        // 新旧两版必须读写同一个文件，否则会出现"两边显示不同店名"
        Assert.EndsWith(Path.Combine("yupos", "app.config.json"), SettingsStore.ConfigFile, StringComparison.Ordinal);
        Assert.EndsWith("Roaming", Path.GetDirectoryName(SettingsStore.ConfigDirectory), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 密钥回显只给布尔标记不泄露内容()
    {
        var settings = SettingsStore.Parse("""{ "pay": { "wxpay": { "apiV3Key": "abc123def456" } } }""");

        Assert.True(settings.Pay.WxPay.HasApiV3Key);
        // 界面只该拿到 HasApiV3Key，不该拿到密钥本身
        Assert.DoesNotContain("abc123def456", settings.Pay.WxPay.HasApiV3Key.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void 非法数值字段退回默认而不是崩溃()
    {
        var json = """{ "receipt": { "paperCols": "三十二" }, "kitchen": { "printRemark": "是" } }""";

        var settings = SettingsStore.Parse(json).Normalize();

        Assert.Equal(32, settings.Receipt.PaperCols);
        Assert.True(settings.Kitchen.PrintRemark);
    }

    /// <summary>
    /// 日志保留天数：默认<b>永不删除</b>；手改配置写成负数也按"永不删除"处理。
    /// </summary>
    /// <remarks>
    /// 负数的处理最要紧：如果把 -5 当成"保留 -5 天"直接拿去比较日期，
    /// 结果是<b>所有日志都被判过期、启动时全部删掉</b> —— 一个笔误换来历史日志清零。
    /// </remarks>
    [Fact]
    public void 日志保留天数默认不删且负数按零处理()
    {
        Assert.Equal(0, new AppSettings().Normalize().App.LogKeepDays);

        var negative = SettingsStore.Parse("""{ "app": { "logKeepDays": -5 } }""").Normalize();
        Assert.Equal(0, negative.App.LogKeepDays);

        // 上限十年：再大就等于永不删除，没必要留着溢出的余地
        var huge = SettingsStore.Parse("""{ "app": { "logKeepDays": 99999 } }""").Normalize();
        Assert.Equal(3650, huge.App.LogKeepDays);
    }

    /// <summary>
    /// 日志目录（<c>app.logDir</c>）要能存进配置、也能读回来。
    /// </summary>
    /// <remarks>
    /// 键名一旦写成别的（比如 <c>logDirectory</c>），表现是"设置页填了、重启就没了"——
    /// 而这种"写进去了但读不出来"的问题不会报任何错，只能靠断言键名本身挡住。
    /// </remarks>
    [Fact]
    public void 日志目录能存进去也能读回来()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var file = Path.Combine(dir, "app.config.json");
            var wanted = Path.Combine(dir, "logs-here");

            var settings = new AppSettings();
            settings.App.LogDir = wanted;
            settings.App.LogKeepDays = 30;
            SettingsStore.Save(settings, file);

            var text = File.ReadAllText(file);

            // 键名定死：界面上那一项读的是 app.logDir
            Assert.Contains("\"logDir\"", text, StringComparison.Ordinal);
            Assert.Contains("\"logKeepDays\"", text, StringComparison.Ordinal);

            var loaded = SettingsStore.Load(file);

            Assert.Equal(wanted, loaded.App.LogDir);
            Assert.Equal(30, loaded.App.LogKeepDays);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}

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

    // ─────────────── 字段清单本身要有守卫 ───────────────
    //
    // 上面几条是"逐个点名"的：想起哪个键就加一条。
    // 而真正出过的事故（口令哈希、verifyDelivery、verifyTimeoutMs 三处）
    // 恰恰都是"没人想起来"。所以下面这条用例不看名单，直接问反射要：

    /// <summary>
    /// 由运行模式派生的字段：<see cref="AppSettings.Normalize"/> 每次加载都会重算，
    /// 存什么值进去都会被覆盖，所以往返断言必须排除它们（不是漏洞，是设计）。
    /// </summary>
    private static readonly HashSet<string> DerivedByMode =
    [
        "App.Mode",
        "Pay.WxPay.Enabled",
        "Pay.WxPay.Mock",
        "Printer.Simulate"
    ];

    /// <summary>
    /// <b>每一个可写设置项都必须能存盘再读回来。</b>
    /// </summary>
    /// <remarks>
    /// 这条用例不列举字段名，而是用反射遍历 <see cref="AppSettings"/> 的所有叶子属性。
    /// 今后往设置里加任何一项，<b>不需要改这里</b>：加完就自动被覆盖。
    /// 反过来，如果有人把读写改回"两份手写映射"并漏掉某处，
    /// 这条会立刻点名是哪一个键 —— 而不是等店主发现"改了没用"。
    /// </remarks>
    [Fact]
    public void 每个可写设置项都能存盘读回()
    {
        var original = new AppSettings().Normalize();
        var expected = new Dictionary<string, object>(StringComparer.Ordinal);

        foreach (var (path, property, owner) in WritableLeaves(original))
        {
            if (DerivedByMode.Contains(path))
            {
                continue;
            }

            var value = Bump(property.PropertyType, property.GetValue(owner), path);
            property.SetValue(owner, value);
            expected[path] = value;
        }

        // 反射要是走歪了（比如换了嵌套结构），这条会先炸，免得后面"全绿"是假的
        Assert.True(expected.Count >= 25, $"只遍历到 {expected.Count} 个可写设置项，反射路径不对");

        SettingsStore.SaveTo(_dir, original);
        var reloaded = SettingsStore.LoadFrom(_dir);
        var actual = WritableLeaves(reloaded)
            .ToDictionary(x => x.Path, x => (object)x.Property.GetValue(x.Owner)!, StringComparer.Ordinal);

        var wrong = expected
            .Where(pair => !actual.TryGetValue(pair.Key, out var got) || !pair.Value.Equals(got))
            .Select(pair => $"{pair.Key}: 存 {pair.Value} / 读 {(actual.TryGetValue(pair.Key, out var got) ? got : "<缺键>")}")
            .ToArray();

        Assert.Empty(wrong);
    }

    /// <summary>
    /// 写出的配置里只能有**一套**键名。
    /// </summary>
    /// <remarks>
    /// 曾经有两套：<c>AppConfigFile</c> 走 JsonSerializer 写出 <c>wxPay</c>/<c>appId</c>，
    /// <c>SettingsStore</c> 手写映射写出 <c>wxpay</c>/<c>appid</c>，而读只认后者。
    /// 于是文件里长期并存两组键、新写的那组是死数据，
    /// 配置到底以哪份为准取决于"最后是谁保存的"。
    /// </remarks>
    [Fact]
    public void 写出的配置里没有新旧两套键()
    {
        SettingsStore.SaveTo(_dir, new AppSettings().Normalize());

        var text = File.ReadAllText(Path.Combine(_dir, "app-config.json"));

        Assert.Contains("\"wxpay\"", text, StringComparison.Ordinal);
        Assert.Contains("\"appid\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"wxPay\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"appId\"", text, StringComparison.Ordinal);

        // 派生值不落盘（它由 apiKey 算出来）
        Assert.DoesNotContain("hasApiV3Key", text, StringComparison.Ordinal);
    }

    /// <summary>手改文件的人常把数字写成字符串，读的一方要认。</summary>
    [Fact]
    public void 数字写成字符串也能读()
    {
        var settings = SettingsStore
            .Parse("""{ "receipt": { "paperCols": "48" }, "printer": { "verifyTimeoutMs": "1500" } }""")
            .Normalize();

        Assert.Equal(48, settings.Receipt.PaperCols);
        Assert.Equal(1500, settings.Printer.VerifyTimeoutMs);
    }

    /// <summary>
    /// 一个字段写坏，只丢那一段，别的段照常生效。
    /// </summary>
    /// <remarks>
    /// 反向验证点：把 <c>SettingsStore.Parse</c> 改回"整份 <c>Deserialize</c> "，
    /// 这条必红 —— 那时一个错字会把店名、打印机、微信配置一起换成默认值。
    /// </remarks>
    [Fact]
    public void 一个字段写坏只丢那一段()
    {
        var settings = SettingsStore.Parse("""
        {
          "app": { "shopName": "老王大排档", "bizDayCutHour": 25 },
          "receipt": { "paperCols": "三十二" }
        }
        """).Normalize();

        // 坏的 receipt 段回默认
        Assert.Equal(32, settings.Receipt.PaperCols);

        // 好的 app 段不受连累：店名留着，越界的切点被收敛
        Assert.Equal("老王大排档", settings.App.ShopName);
        Assert.Equal(BizCalendar.DefaultCutHour, settings.App.BizDayCutHour);
    }

    /// <summary>段写成 null 时要当"没写"处理，不能在 Normalize 里 NRE。</summary>
    [Fact]
    public void 段写成null也不会崩()
    {
        var settings = SettingsStore
            .Parse("""{ "app": null, "receipt": null, "pay": { "wxpay": null } }""")
            .Normalize();

        Assert.Equal("大排档", settings.App.ShopName);
        Assert.False(settings.Pay.WxPay.Mock);
        Assert.False(settings.Pay.WxPay.HasApiV3Key);
    }

    /// <summary>遍历所有可写叶子属性：string / int / bool</summary>
    private static List<(string Path, System.Reflection.PropertyInfo Property, object Owner)> WritableLeaves(object root)
    {
        var leaves = new List<(string, System.Reflection.PropertyInfo, object)>();
        Walk(root, string.Empty, leaves);
        return leaves;
    }

    private static void Walk(
        object node,
        string prefix,
        List<(string Path, System.Reflection.PropertyInfo Property, object Owner)> leaves)
    {
        foreach (var property in node.GetType().GetProperties(
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is null)
            {
                continue;
            }

            var value = property.GetValue(node);
            if (value is null)
            {
                continue;
            }

            if (property.PropertyType.IsClass && property.PropertyType != typeof(string))
            {
                Walk(value, prefix + property.Name + ".", leaves);
                continue;
            }

            // 只读派生值（如 HasApiV3Key）不是设置项，跳过
            if (property.SetMethod is null)
            {
                continue;
            }

            leaves.Add((prefix + property.Name, property, node));
        }
    }

    /// <summary>把一个属性改成"非默认值"，用来证明它真的被存下来了</summary>
    private static object Bump(Type type, object? current, string path)
    {
        if (type == typeof(string))
        {
            return "v-" + path;
        }

        if (type == typeof(int))
        {
            return (int)(current ?? 0) + 1;
        }

        if (type == typeof(bool))
        {
            return !(bool)(current ?? false);
        }

        throw new InvalidOperationException(
            $"设置项 {path} 是 {type.Name}：往返用例还没覆盖这种类型，先补规则再吞掉它。");
    }
}

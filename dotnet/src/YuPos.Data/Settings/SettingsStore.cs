using System.Text.Json;
using System.Text.Json.Nodes;
using YuPos.Domain.Runtime;

using YuPos.Data.Files;

namespace YuPos.Data.Settings;

/// <summary>
/// 应用设置的读写。
///
/// <para>
/// 与旧版共用同一个文件：<c>%APPDATA%\yupos\app.config.json</c>。
/// 共用是刻意的 —— 重构期间新旧两版并行跑，店主在旧版改的店名应该立刻被新版读到。
/// </para>
///
/// <para><b>读取策略：宽容</b></para>
/// <list type="bullet">
///   <item>只认识的字段才覆盖默认值，不认识的键一律忽略（现场配置里可能有已移除的字段）；</item>
///   <item>缺失字段用默认值（现场配置可能是几个版本前写的）；</item>
///   <item>文件损坏或不是合法 JSON 时<b>不抛异常</b>，回退到全默认并记一条警告 ——
///     收银机不该因为一个配置文件坏了就开不了张。</item>
/// </list>
///
/// <para><b>写入策略：合并</b>：保存时基于原文件做增量覆盖，保留不认识的键。
/// 否则新版保存一次就会把旧版还在用的字段抹掉。</para>
/// </summary>
public static class SettingsStore
{
    /// <summary>配置文件所在的目录（与旧版一致）</summary>
    public static string ConfigDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "yupos");

    /// <summary>配置文件路径（与旧版一致）</summary>
    public static string ConfigFile => Path.Combine(ConfigDirectory, "app.config.json");

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 读取设置。文件不存在或读不动时返回全默认（不抛异常）。
    /// </summary>
    /// <param name="file">配置文件路径；为空则用默认路径</param>
    /// <param name="warn">可选的警告回调（用于把"配置坏了"记进日志）</param>
    public static AppSettings Load(string? file = null, Action<string>? warn = null)
    {
        var path = string.IsNullOrWhiteSpace(file) ? ConfigFile : file;

        if (!File.Exists(path))
        {
            return new AppSettings().Normalize();
        }

        try
        {
            var json = File.ReadAllText(path);
            return Parse(json).Normalize();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 配置坏了不该让收银机开不了张：退回默认值，让程序起得来
            warn?.Invoke($"配置文件读取失败，已改用默认设置：{ex.Message}");
            return new AppSettings().Normalize();
        }
    }

    /// <summary>从 JSON 文本解析设置（供测试直接喂字符串）</summary>
    public static AppSettings Parse(string json)
    {
        var settings = new AppSettings();
        var root = JsonNode.Parse(json) as JsonObject;
        if (root is null)
        {
            return settings;
        }

        var app = Object(root, "app");
        settings.App.ShopName = String(app, "shopName", settings.App.ShopName);
        settings.App.ShopPhone = String(app, "shopPhone", settings.App.ShopPhone);
        settings.App.MachineNo = String(app, "machineNo", settings.App.MachineNo);
        settings.App.OrderNoPrefix = String(app, "orderNoPrefix", settings.App.OrderNoPrefix);
        settings.App.Mode = String(app, "mode", settings.App.Mode);
        settings.App.OutputDir = String(app, "outputDir", settings.App.OutputDir);

        // 营业日切点：越界值在读取处就收敛（0~23 之外回落默认），
        // 不然一个手抖写成的 25 会让"凌晨的单算哪天"变成另一套口径
        settings.App.BizDayCutHour = BizCalendar.NormalizeCutHour(
            Int(app, "bizDayCutHour", settings.App.BizDayCutHour));

        // **登录口令哈希必须读回来**。原来读写两端都漏了这个键，
        // 于是"设了口令 → 重启 → HasPassword 为 false → 免口令放行"，
        // 入口保护整体归零，而设置页还回"已设置口令：下次启动需要输入口令"。
        settings.App.LoginPasswordHash = String(app, "loginPasswordHash", settings.App.LoginPasswordHash);

        var receipt = Object(root, "receipt");
        settings.Receipt.Title = String(receipt, "title", settings.Receipt.Title);
        settings.Receipt.Footer = String(receipt, "footer", settings.Receipt.Footer);
        settings.Receipt.PaperCols = Int(receipt, "paperCols", settings.Receipt.PaperCols);
        settings.Receipt.PrintTwoCopies = Bool(receipt, "printTwoCopies", settings.Receipt.PrintTwoCopies);

        var kitchen = Object(root, "kitchen");
        settings.Kitchen.PaperCols = Int(kitchen, "paperCols", settings.Kitchen.PaperCols);
        settings.Kitchen.PrintRemark = Bool(kitchen, "printRemark", settings.Kitchen.PrintRemark);

        var printer = Object(root, "printer");
        settings.Printer.Simulate = Bool(printer, "simulate", settings.Printer.Simulate);
        settings.Printer.SimulateDir = String(printer, "simulateDir", settings.Printer.SimulateDir);

        // 送达确认的两项同理：定义了却读不回来就是"哑开关"，改配置毫无作用
        settings.Printer.VerifyDelivery = Bool(printer, "verifyDelivery", settings.Printer.VerifyDelivery);
        settings.Printer.VerifyTimeoutMs = Int(printer, "verifyTimeoutMs", settings.Printer.VerifyTimeoutMs);

        var pay = Object(root, "pay");
        settings.Pay.AllowReverseFallback = Bool(pay, "allowReverseFallback", settings.Pay.AllowReverseFallback);

        var wx = Object(pay, "wxpay");
        settings.Pay.WxPay.Enabled = Bool(wx, "enabled", settings.Pay.WxPay.Enabled);
        settings.Pay.WxPay.ApiBase = String(wx, "apiBase", settings.Pay.WxPay.ApiBase);
        settings.Pay.WxPay.ApiBaseStandby = String(wx, "apiBaseStandby", settings.Pay.WxPay.ApiBaseStandby);
        settings.Pay.WxPay.AppId = String(wx, "appid", settings.Pay.WxPay.AppId);
        settings.Pay.WxPay.MchId = String(wx, "mchId", settings.Pay.WxPay.MchId);
        settings.Pay.WxPay.DeviceInfo = String(wx, "deviceInfo", settings.Pay.WxPay.DeviceInfo);
        settings.Pay.WxPay.ApiKey = String(wx, "apiKey", settings.Pay.WxPay.ApiKey);
        settings.Pay.WxPay.SignType = String(wx, "signType", settings.Pay.WxPay.SignType);
        settings.Pay.WxPay.CertFile = String(wx, "certFile", settings.Pay.WxPay.CertFile);
        settings.Pay.WxPay.KeyFile = String(wx, "keyFile", settings.Pay.WxPay.KeyFile);
        settings.Pay.WxPay.SpbillCreateIp = String(wx, "spbillCreateIp", settings.Pay.WxPay.SpbillCreateIp);
        settings.Pay.WxPay.Mock = Bool(wx, "mock", settings.Pay.WxPay.Mock);

        return settings;
    }

    /// <summary>
    /// 保存设置。
    /// </summary>
    /// <remarks>
    /// 基于已有文件做**增量合并**，保留不认识的键：
    /// 否则新版保存一次就会把旧版还在用的字段抹掉，
    /// 回退到旧版时会发现配置莫名少了几项。
    /// </remarks>
    public static void Save(AppSettings settings, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var path = string.IsNullOrWhiteSpace(file) ? ConfigFile : file;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var root = new JsonObject();
        if (File.Exists(path))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
            }
            catch (JsonException)
            {
                root = new JsonObject();
            }
        }

        Apply(root, settings);

        File.WriteAllText(path, root.ToJsonString(WriteOptions));
    }

    /// <summary>
    /// 配置目录里的 <c>app-config.json</c>（与菜单、桌台同一个文件）。
    /// </summary>
    public static string PathIn(string directory) => ConfigFiles.Combine(directory, "app-config.json");

    /// <summary>
    /// 从配置目录读设置：<c>app-config.json</c> 的 settings 段优先。
    /// </summary>
    /// <remarks>
    /// <b>为什么有 fallback</b>：老版本把设置写在
    /// <c>%APPDATA%\yupos\app.config.json</c>（另一个文件、另一个目录）。
    /// 新文件里还没 settings 段时读一次老文件，并明确告诉店主"那份old文件可以删了"。
    /// 下一次保存就落进新文件，此后不再看老文件。
    /// </remarks>
    public static AppSettings LoadFrom(string directory, Action<string>? warn = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var path = PathIn(directory);

        if (File.Exists(path))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;

                if (root?["settings"] is JsonObject settings)
                {
                    // **必须 Normalize**：它会重算模式派生字段、并把核对不合理的值夹回区间
                    // （例如 verifyTimeoutMs）。原来这条路径少了这一步，
                    // 于是手改配置填个 999999 会原样生效 —— 每张小票卡 10 分钟。
                    return Parse(settings.ToJsonString()).Normalize();
                }
            }
            catch (JsonException)
            {
                // 文件坏了：交给"老文件 / 默认值"这条兜底路径，别让程序起不来
            }
        }

        var legacy = Load(null, warn);

        if (File.Exists(ConfigFile))
        {
            warn?.Invoke(
                $"已把旧的 {ConfigFile} 合并进 {path}（下次保存就写新文件，那份旧文件可以删了）");
        }

        return legacy;
    }

    /// <summary>
    /// 把设置写进配置目录的 <c>app-config.json</c>：<b>只替换 settings 段</b>，
    /// 桌台/操作员/打印机三段原样保留。
    /// </summary>
    public static void SaveTo(string directory, AppSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(settings);

        var path = PathIn(directory);

        var root = new JsonObject();
        if (File.Exists(path))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
            }
            catch (JsonException)
            {
                root = new JsonObject();
            }
        }

        Apply(Ensure(root, "settings"), settings);

        // 走同一个原子写：先 .tmp 再替换，并留一份 .bak
        ConfigFiles.Write(path, root.ToJsonString(WriteOptions), DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>把设置摊平进一个 JSON 对象（老文件与 app-config.json 的 settings 段共用）</summary>
    private static void Apply(JsonObject root, AppSettings settings)
    {
        var app = Ensure(root, "app");
        app["shopName"] = settings.App.ShopName;
        app["shopPhone"] = settings.App.ShopPhone;
        app["machineNo"] = settings.App.MachineNo;
        app["orderNoPrefix"] = settings.App.OrderNoPrefix;
        app["mode"] = settings.App.Mode;
        app["outputDir"] = settings.App.OutputDir;
        app["bizDayCutHour"] = settings.App.BizDayCutHour;
        app["loginPasswordHash"] = settings.App.LoginPasswordHash;

        var receipt = Ensure(root, "receipt");
        receipt["title"] = settings.Receipt.Title;
        receipt["footer"] = settings.Receipt.Footer;
        receipt["paperCols"] = settings.Receipt.PaperCols;
        receipt["printTwoCopies"] = settings.Receipt.PrintTwoCopies;

        var kitchen = Ensure(root, "kitchen");
        kitchen["paperCols"] = settings.Kitchen.PaperCols;
        kitchen["printRemark"] = settings.Kitchen.PrintRemark;

        var printer = Ensure(root, "printer");
        printer["simulate"] = settings.Printer.Simulate;
        printer["simulateDir"] = settings.Printer.SimulateDir;
        printer["verifyDelivery"] = settings.Printer.VerifyDelivery;
        printer["verifyTimeoutMs"] = settings.Printer.VerifyTimeoutMs;

        var pay = Ensure(root, "pay");
        pay["allowReverseFallback"] = settings.Pay.AllowReverseFallback;

        var wx = Ensure(pay, "wxpay");
        wx["enabled"] = settings.Pay.WxPay.Enabled;
        wx["apiBase"] = settings.Pay.WxPay.ApiBase;
        wx["apiBaseStandby"] = settings.Pay.WxPay.ApiBaseStandby;
        wx["appid"] = settings.Pay.WxPay.AppId;
        wx["mchId"] = settings.Pay.WxPay.MchId;
        wx["deviceInfo"] = settings.Pay.WxPay.DeviceInfo;
        wx["apiKey"] = settings.Pay.WxPay.ApiKey;
        wx["signType"] = settings.Pay.WxPay.SignType;
        wx["certFile"] = settings.Pay.WxPay.CertFile;
        wx["keyFile"] = settings.Pay.WxPay.KeyFile;
        wx["spbillCreateIp"] = settings.Pay.WxPay.SpbillCreateIp;
        wx["mock"] = settings.Pay.WxPay.Mock;
    }

    private static JsonObject Object(JsonObject? parent, string name) =>
        parent?[name] as JsonObject ?? new JsonObject();

    private static JsonObject Ensure(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private static string String(JsonObject source, string name, string fallback) =>
        source[name]?.GetValue<string>() is { } value ? value : fallback;

    private static int Int(JsonObject source, string name, int fallback)
    {
        try
        {
            return source[name]?.GetValue<int>() ?? fallback;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return fallback;
        }
    }

    private static bool Bool(JsonObject source, string name, bool fallback)
    {
        try
        {
            return source[name]?.GetValue<bool>() ?? fallback;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return fallback;
        }
    }
}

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
    /// <remarks>
    /// <para>
    /// <b>不再逐字段手写</b>：这里原来有 37 行 <c>settings.App.ShopName = String(app, "shopName", …)</c>
    /// 这样的映射，与写出端的 30 行逐字段映射各写一遍。字段名全靠人肉同步，
    /// 加一个设置项漏改一处，就是"设置页显示已保存、重启后还是旧值"，
    /// 而且编译器一个字都不会说。现在字段名只由 <see cref="AppSettings"/> 上的
    /// <c>JsonPropertyName</c> 决定，读写自动一致。
    /// </para>
    /// <para>
    /// <b>宽容读</b>：缺失的字段保留默认值；多出来的键忽略；
    /// 数字写成字符串也能读（见 <see cref="ConfigFiles.Json"/>）。
    /// </para>
    /// </remarks>
    /// <exception cref="JsonException">文本不是合法 JSON —— 由调用方决定回退默认值</exception>
    public static AppSettings Parse(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root)
        {
            return new AppSettings();
        }

        // **逐段解析**，不是整份一次性反序列化。
        // 一次性反序列化的问题：`"paperCols": "三十二"` 这样一个手改错的字
        // 会让整份文件抛 JsonException，于是店名、打印机、微信配置全回默认值 ——
        // 一个错字换来"重填一遍配置"。分段之后，坏的只是那一段。
        return new AppSettings
        {
            App = Section<AppSettings.AppSection>(root, "app"),
            Receipt = Section<AppSettings.ReceiptSection>(root, "receipt"),
            Kitchen = Section<AppSettings.KitchenSection>(root, "kitchen"),
            Printer = Section<AppSettings.PrinterSection>(root, "printer"),
            Pay = Section<AppSettings.PaySection>(root, "pay")
        };
    }

    /// <summary>解析一个段；缺失或段内有读不动的值就给默认段</summary>
    private static T Section<T>(JsonObject root, string name)
        where T : new()
    {
        if (root[name] is not JsonObject node)
        {
            return new T();
        }

        try
        {
            return node.Deserialize<T>(ConfigFiles.Json) ?? new T();
        }
        catch (JsonException)
        {
            return new T();
        }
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
    /// <remarks>
    /// <b>一次序列化 + 递归合并，不再逐字段写 30 行</b>：键名来自
    /// <see cref="AppSettings"/> 上的标注，与 <see cref="Parse"/> 天然一致。
    /// 合并语义必须保留 —— 目标对象里不认识的键原样留着
    /// （旧版还在用的 <c>pay.defaultMode</c> 不能被新版一次保存抹掉），
    /// 所以是"逐键覆盖"而不是"整段替换"。
    /// </remarks>
    private static void Apply(JsonObject target, AppSettings settings)
    {
        if (JsonSerializer.SerializeToNode(settings, ConfigFiles.Json) is JsonObject node)
        {
            MergeInto(target, node);
        }
    }

    /// <summary>把 <paramref name="source"/> 的键递归覆盖进 <paramref name="target"/>，不动其余的键</summary>
    private static void MergeInto(JsonObject target, JsonObject source)
    {
        // 先 ToList 再写：遍历源的同时给目标赋值，会撞上同一个 JsonNode 的两处引用
        foreach (var (key, value) in source.ToList())
        {
            if (value is JsonObject child && target[key] is JsonObject existing)
            {
                MergeInto(existing, child);
            }
            else
            {
                target[key] = value?.DeepClone();
            }
        }
    }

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
}

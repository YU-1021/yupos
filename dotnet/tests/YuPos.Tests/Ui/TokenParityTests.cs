using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace YuPos.Tests.Ui;

/// <summary>
/// 定位仓库里的文件（测试从 bin/ 运行，要向上找到仓库根）。
/// </summary>
internal static class RepoPaths
{
    public static string Root { get; } = Locate();

    /// <summary>旧版渲染层的样式表（设计令牌的权威来源）</summary>
    public static string LegacyStyleCss => Path.Combine(Root, "src", "renderer", "src", "style.css");

    /// <summary>WPF 令牌表</summary>
    public static string TokensXaml => Path.Combine(Root, "dotnet", "src", "YuPos.App", "Themes", "Tokens.xaml");

    /// <summary>WPF 控件样式表</summary>
    public static string ControlsXaml => Path.Combine(Root, "dotnet", "src", "YuPos.App", "Themes", "Controls.xaml");

    /// <summary>App 项目根目录（用于扫描 XAML 卫生）</summary>
    public static string AppRoot => Path.Combine(Root, "dotnet", "src", "YuPos.App");

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "dotnet"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "renderer")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException($"未能从 {AppContext.BaseDirectory} 向上找到仓库根目录");
    }
}

/// <summary>
/// **令牌 1:1 映射的机器校验**。
///
/// <para>
/// 这是 P4 最重要的一道验收：直接把旧版的 <c>style.css</c> 与新的 <c>Tokens.xaml</c>
/// 逐值比对，而不是"看着差不多"。
/// </para>
///
/// <para>
/// 为什么值得这么做：换 UI 技术栈时最容易悄悄走样的就是配色与间距 ——
/// 改一个色值、把 12px 写成 10px，谁也不会在代码评审里发现，
/// 但用户一眼就看出"跟以前不一样了"。
/// </para>
///
/// <para>失败时的提示会直接告诉你"哪个令牌、期望什么、实际什么"，照着改即可。</para>
/// </summary>
public class TokenParityTests
{
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>从 CSS 的 :root 块里取出全部设计令牌</summary>
    private static Dictionary<string, string> ReadCssTokens()
    {
        Assert.True(File.Exists(RepoPaths.LegacyStyleCss), $"旧版样式表不存在：{RepoPaths.LegacyStyleCss}");

        var css = File.ReadAllText(RepoPaths.LegacyStyleCss);
        var rootMatch = Regex.Match(css, @":root\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline);
        Assert.True(rootMatch.Success, "旧版样式表里找不到 :root 块");

        var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(rootMatch.Groups["body"].Value, @"(--[\w-]+)\s*:\s*([^;]+);"))
        {
            tokens[match.Groups[1].Value] = match.Groups[2].Value.Trim();
        }

        return tokens;
    }

    /// <summary>读取 XAML 里的资源键 → 原始值</summary>
    private static Dictionary<string, string> ReadXamlResources(string path)
    {
        Assert.True(File.Exists(path), $"XAML 不存在：{path}");

        var document = XDocument.Load(path);
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var element in document.Root!.Elements())
        {
            var key = element.Attribute(XName.Get("Key", XamlNs))?.Value;
            if (key is null)
            {
                continue;
            }

            // Color / x:Double 用元素文本；其余（画刷、效果）用关键属性
            var value = element.Name.LocalName switch
            {
                "Color" or "Double" => element.Value.Trim(),
                "SolidColorBrush" => element.Attribute("Color")?.Value ?? string.Empty,
                "CornerRadius" => element.Value.Trim(),
                _ => element.Value.Trim()
            };

            resources[key] = value;
        }

        return resources;
    }

    /// <summary>
    /// CSS 令牌名 → XAML 资源键。
    /// </summary>
    /// <remarks>
    /// 只有 <c>--shadow</c>（不带后缀）是个特例，映射到 <c>Shadow.Default</c> ——
    /// 叫 <c>Shadow</c> 会与另外两个阴影的前缀混在一起，反而不好读。
    /// </remarks>
    private static string ToResourceKey(string cssName)
    {
        var body = cssName.StartsWith("--", StringComparison.Ordinal) ? cssName[2..] : cssName;

        if (body == "shadow")
        {
            return "Shadow.Default";
        }

        var parts = body.Split('-');
        return parts[0] switch
        {
            // 注意：要把连字符**保留**着交给 Pascal —— 它按连字符分段再逐段首字母大写，
            // 提前 join 掉连字符会导致只有整体首字母大写（C.Primarydim 这种错误）
            "c" => "C." + Pascal(string.Join('-', parts.Skip(1))),
            "sp" => "Sp." + parts[1],
            "radius" => parts.Length == 1 ? "Radius" : "Radius." + Pascal(parts[1]),
            "shadow" => "Shadow." + Pascal(parts[1]),
            "fs" => "Fs." + Pascal(parts[1]),
            "topbar" => "TopbarH",
            _ => Pascal(body)
        };
    }

    /// <summary>
    /// 把颜色值规范成 6 位 RGB（去掉 # 与可能的 AA 透明度前缀），便于跨 CSS/WPF 比对。
    /// </summary>
    private static string NormalizeRgb(string value)
    {
        var hex = value.TrimStart('#').ToUpperInvariant();
        return hex.Length == 8 ? hex[2..] : hex;
    }
    private static string Pascal(string text) =>
        string.Concat(text.Split('-').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));

    [Fact]
    public void 旧版令牌数量应为57个()
    {
        // 这个数字是"1:1 映射"的分母。如果旧版加了令牌，这里会提醒你同步
        Assert.Equal(57, ReadCssTokens().Count);
    }

    [Fact]
    public void 每个颜色令牌都按原值映射()
    {
        var css = ReadCssTokens();
        var xaml = ReadXamlResources(RepoPaths.TokensXaml);

        var problems = new List<string>();
        var checkedCount = 0;

        foreach (var (name, value) in css)
        {
            if (!value.StartsWith('#'))
            {
                continue;
            }

            checkedCount++;
            var key = ToResourceKey(name);

            if (!xaml.TryGetValue(key, out var actual))
            {
                problems.Add($"{name} → 缺少资源 {key}");
                continue;
            }

            // CSS #rrggbb ↔ WPF #AArrggbb：只比 RGB，且忽略大小写
            if (!string.Equals(NormalizeRgb(actual), NormalizeRgb(value), StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} → {key}：期望 {value}，实际 {actual}");
            }
        }

        Assert.True(problems.Count == 0, $"颜色令牌映射不一致：\n  {string.Join("\n  ", problems)}");
        Assert.True(checkedCount >= 30, $"只校验了 {checkedCount} 个颜色令牌，可能解析出问题");
    }

    [Fact]
    public void 间距圆角字号都按原值映射()
    {
        var css = ReadCssTokens();
        var xaml = ReadXamlResources(RepoPaths.TokensXaml);

        var problems = new List<string>();
        var checkedCount = 0;

        foreach (var (name, value) in css)
        {
            if (!value.EndsWith("px", StringComparison.Ordinal))
            {
                continue;
            }

            checkedCount++;
            var key = ToResourceKey(name);

            if (!xaml.TryGetValue(key, out var actual))
            {
                problems.Add($"{name} → 缺少资源 {key}");
                continue;
            }

            var expected = double.Parse(value[..^2], CultureInfo.InvariantCulture);
            if (!double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var actualNumber))
            {
                problems.Add($"{name} → {key}：期望数值 {expected}，实际不是数值「{actual}」");
                continue;
            }

            if (Math.Abs(expected - actualNumber) > 0.001)
            {
                problems.Add($"{name} → {key}：期望 {expected}，实际 {actualNumber}");
            }
        }

        Assert.True(problems.Count == 0, $"尺寸令牌映射不一致：\n  {string.Join("\n  ", problems)}");
        Assert.True(checkedCount >= 15, $"只校验了 {checkedCount} 个尺寸令牌，可能解析出问题");
    }

    /// <summary>
    /// 阴影是 CSS 简写 <c>0 1px 2px rgba(...)</c>，要拆成 Depth/Blur/Color/Opacity 四项比对。
    /// </summary>
    [Fact]
    public void 阴影令牌拆成四项后逐项一致()
    {
        var css = ReadCssTokens();
        var xaml = ReadXamlResources(RepoPaths.TokensXaml);

        var problems = new List<string>();
        var shadowTokens = css.Where(kv => kv.Key.StartsWith("--shadow", StringComparison.Ordinal)).ToArray();

        Assert.Equal(3, shadowTokens.Length);

        foreach (var (name, value) in shadowTokens)
        {
            // 形如：0 1px 2px rgba(16, 24, 40, 0.06)
            // 注意 CSS 允许 0 不带单位，所以 px 必须是可选的
            var match = Regex.Match(
                value,
                @"^\s*(?<x>-?[\d.]+)(?:px)?\s+(?<y>-?[\d.]+)(?:px)?\s+(?<blur>[\d.]+)(?:px)?\s+" +
                @"rgba\((?<r>\d+),\s*(?<g>\d+),\s*(?<b>\d+),\s*(?<a>[\d.]+)\)\s*$");

            Assert.True(match.Success, $"{name} 的 CSS 值解析失败：{value}");

            var prefix = ToResourceKey(name);
            var expectedDepth = double.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture);
            var expectedBlur = double.Parse(match.Groups["blur"].Value, CultureInfo.InvariantCulture);
            var expectedOpacity = double.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture);
            var expectedColor = $"#{int.Parse(match.Groups["r"].Value, CultureInfo.InvariantCulture):X2}"
                + $"{int.Parse(match.Groups["g"].Value, CultureInfo.InvariantCulture):X2}"
                + $"{int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture):X2}";

            problems.AddRange(CompareNumber(xaml, $"{prefix}.Depth", expectedDepth));
            problems.AddRange(CompareNumber(xaml, $"{prefix}.Blur", expectedBlur));
            problems.AddRange(CompareNumber(xaml, $"{prefix}.Opacity", expectedOpacity));

            if (!xaml.TryGetValue($"{prefix}.Color", out var color))
            {
                problems.Add($"{name} → 缺少资源 {prefix}.Color");
            }
            else if (!string.Equals(NormalizeRgb(color), NormalizeRgb(expectedColor), StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} → {prefix}.Color：期望 {expectedColor}，实际 {color}");
            }
        }

        Assert.True(problems.Count == 0, $"阴影令牌映射不一致：\n  {string.Join("\n  ", problems)}");
    }

    private static IEnumerable<string> CompareNumber(
        IReadOnlyDictionary<string, string> xaml,
        string key,
        double expected)
    {
        if (!xaml.TryGetValue(key, out var actual))
        {
            yield return $"缺少资源 {key}";
            yield break;
        }

        if (!double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var actualNumber))
        {
            yield return $"{key}：期望数值 {expected}，实际不是数值「{actual}」";
            yield break;
        }

        if (Math.Abs(expected - actualNumber) > 0.001)
        {
            yield return $"{key}：期望 {expected}，实际 {actualNumber}";
        }
    }

    /// <summary>
    /// 间距刻度必须是 4 的倍数。
    /// </summary>
    /// <remarks>
    /// 旧版踩过"随手写 7px/10px/14px"导致界面看着不齐的坑，
    /// 后来统一成 4 的倍数刻度。这条守着别退回去。
    /// </remarks>
    [Fact]
    public void 间距与圆角刻度必须是四的倍数()
    {
        var xaml = ReadXamlResources(RepoPaths.TokensXaml);

        foreach (var key in new[] { "Sp.1", "Sp.2", "Sp.3", "Sp.4", "Sp.5", "Sp.6" })
        {
            var value = double.Parse(xaml[key], CultureInfo.InvariantCulture);
            Assert.True(value > 0 && value % 4 == 0, $"{key} = {value}，不是 4 的正倍数");
        }

        // 圆角除 pill（999）外也要是 4 的倍数
        foreach (var key in new[] { "Radius.Sm", "Radius", "Radius.Lg" })
        {
            var value = double.Parse(xaml[key], CultureInfo.InvariantCulture);
            Assert.True(value % 4 == 0, $"{key} = {value}，不是 4 的倍数");
        }
    }

    [Fact]
    public void 字号必须递增且覆盖小到大的层次()
    {
        var xaml = ReadXamlResources(RepoPaths.TokensXaml);
        var sizes = new[] { "Fs.Xs", "Fs.Sm", "Fs.Base", "Fs.Md", "Fs.Lg", "Fs.Xl" }
            .Select(k => double.Parse(xaml[k], CultureInfo.InvariantCulture))
            .ToArray();

        for (var i = 1; i < sizes.Length; i++)
        {
            Assert.True(sizes[i] > sizes[i - 1], $"字号没有递增：{string.Join(", ", sizes)}");
        }

        Assert.Equal(11, sizes[0]);
        Assert.Equal(22, sizes[^1]);
    }
}

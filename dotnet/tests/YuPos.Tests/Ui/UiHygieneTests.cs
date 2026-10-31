using System.Text.RegularExpressions;

namespace YuPos.Tests.Ui;

/// <summary>
/// UI 卫生检查：把"界面要规整、有逻辑"变成可机器校验的规则。
///
/// <para>
/// 旧版踩过的坑：每个页面各写一套间距与色值，越改越不统一，
/// 最后没人说得清"这个页面为什么比那个页面宽 3 像素"。
/// 令牌化能解决这个问题，但前提是**没有例外** —— 有一条硬编码，就会长出第二条。
/// </para>
///
/// <para>
/// 所以这里扫源码而不是靠人自觉。规则只有两条，都是确凿可判的：
/// </para>
/// <list type="number">
///   <item><b>禁止硬编码色值</b>（除令牌表本身）：颜色只能来自令牌；</item>
///   <item><b>页面里的间距必须走令牌</b>：组件内部固有的内边距放在 Themes 里，
///     页面级布局一律引用 <c>Sp.*</c>。</item>
/// </list>
/// </summary>
public class UiHygieneTests
{
    private static readonly Regex HexColor = new(@"(?<!#)#[0-9a-fA-F]{6,8}\b", RegexOptions.Compiled);

    private static readonly Regex ThicknessAttribute = new(
        @"(?<attr>\b(?:Margin|Padding))\s*=\s*""(?<value>[^""]*)""",
        RegexOptions.Compiled);

    /// <summary>
    /// 去掉 XML 注释后再扫描。
    /// </summary>
    /// <remarks>
    /// 注释里会举例写 <c>{StaticResource ...}</c> 之类的字样（本文件与 App.xaml 都有），
    /// 不剥掉就会把示例当成真实引用，报出"引用了未定义的资源「...」"这种假问题。
    /// </remarks>
    private static string StripXmlComments(string xaml) =>
        Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
    /// <summary>Themes 目录下的全部资源字典</summary>
    internal static IReadOnlyList<string> ThemeFilesPublic() => ThemeFiles();

    private static IReadOnlyList<string> ThemeFiles() =>
        Directory
            .EnumerateFiles(Path.Combine(RepoPaths.AppRoot, "Themes"), "*.xaml", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();
    /// <summary>App 项目里的全部 XAML（不含生成目录）</summary>
    private static IReadOnlyList<string> AppXamlFiles() =>
        Directory
            .EnumerateFiles(RepoPaths.AppRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// 令牌表是唯一允许出现色值字面量的地方 —— 其他文件都必须引用令牌。
    /// </summary>
    [Fact]
    public void 除令牌表外不得出现硬编码色值()
    {
        var tokensFile = Path.GetFullPath(RepoPaths.TokensXaml);
        var problems = new List<string>();

        foreach (var file in AppXamlFiles())
        {
            if (string.Equals(Path.GetFullPath(file), tokensFile, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                // 注释行里允许出现色值（例如解释"旧版是 #1677ff"）
                if (line.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match match in HexColor.Matches(line))
                {
                    problems.Add(
                        $"{Path.GetFileName(file)}:{i + 1} 出现硬编码色值 {match.Value}" +
                        "，请改用 Tokens.xaml 里的 Brush/C 令牌");
                }
            }
        }

        Assert.True(problems.Count == 0, $"发现硬编码色值：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 页面（非 Themes 目录）里的 Margin/Padding 必须用 <c>Sp.*</c> 令牌，
    /// 只允许 0（表示"没有间距"，不是设计值）。
    /// </summary>
    /// <remarks>
    /// 组件内部固有的内边距（按钮的 7,14、标签的 8,1 之类）来自旧版设计，
    /// 应该留在 <c>Themes/Controls.xaml</c> 里定义一次；
    /// 页面级布局要间隔多少，一律引用令牌，这样调整密度只改一处。
    /// </remarks>
    [Fact]
    public void 页面里的间距必须走令牌()
    {
        var themesDir = Path.GetFullPath(Path.Combine(RepoPaths.AppRoot, "Themes"));
        var problems = new List<string>();

        foreach (var file in AppXamlFiles())
        {
            if (Path.GetFullPath(file).StartsWith(themesDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = StripXmlComments(File.ReadAllText(file));
            foreach (Match match in ThicknessAttribute.Matches(text))
            {
                var value = match.Groups["value"].Value.Trim();

                // 令牌引用、绑定、空值都放行
                if (value.Length == 0 ||
                    value.Contains("{StaticResource", StringComparison.Ordinal) ||
                    value.Contains("{Binding", StringComparison.Ordinal) ||
                    value.Contains("{TemplateBinding", StringComparison.Ordinal))
                {
                    continue;
                }

                // 纯 0 放行（表示无间距）
                if (value.Split(',').All(part => part.Trim() == "0"))
                {
                    continue;
                }

                problems.Add(
                    $"{Path.GetFileName(file)} 的 {match.Groups["attr"].Value}=\"{value}\" 不是令牌" +
                    "，请改用 {StaticResource Sp.*}");
            }
        }

        Assert.True(problems.Count == 0, $"页面里出现非令牌间距：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 六个间距令牌都必须真的被用到。
    /// </summary>
    /// <remarks>
    /// 定义了却没人用的令牌会让人怀疑"到底该用哪个"，
    /// 久而久之就有人自己写数值 —— 那令牌化就名存实亡了。
    /// </remarks>
    [Fact]
    public void 间距令牌必须全部被引用()
    {
        var all = string.Concat(AppXamlFiles().Select(f => StripXmlComments(File.ReadAllText(f))));
        var unused = new[] { "Sp.1", "Sp.2", "Sp.3", "Sp.4", "Sp.5", "Sp.6" }
            .Where(key => !all.Contains($"{{StaticResource {key}}}", StringComparison.Ordinal))
            .ToArray();

        Assert.True(unused.Length == 0, $"以下间距令牌定义了却没被引用：{string.Join(", ", unused)}");
    }

    /// <summary>
    /// 控件样式必须以令牌文件为前提，且令牌文件必须排在前面。
    /// </summary>
    /// <remarks>
    /// WPF 的 <c>StaticResource</c> 在加载时就要求资源已存在，
    /// 合并顺序写反会在**启动时**抛异常 —— 而单元测试跑不到启动流程，
    /// 所以在这里把顺序钉住。
    /// </remarks>
    [Fact]
    public void 资源合并顺序必须先令牌后控件()
    {
        var app = File.ReadAllText(Path.Combine(RepoPaths.AppRoot, "App.xaml"));

        var tokensIndex = app.IndexOf("Themes/Tokens.xaml", StringComparison.Ordinal);
        var controlsIndex = app.IndexOf("Themes/Controls.xaml", StringComparison.Ordinal);

        Assert.True(tokensIndex > 0, "App.xaml 未合并 Themes/Tokens.xaml");
        Assert.True(controlsIndex > 0, "App.xaml 未合并 Themes/Controls.xaml");
        Assert.True(tokensIndex < controlsIndex, "Tokens.xaml 必须在 Controls.xaml 之前合并（StaticResource 需要它先就位）");
    }

    /// <summary>每个控件样式都应引用了令牌，而不是自己写死尺寸</summary>
    [Fact]
    public void 控件样式必须引用令牌()
    {
        var controls = File.ReadAllText(RepoPaths.ControlsXaml);

        Assert.Contains("{StaticResource Brush.", controls, StringComparison.Ordinal);
        Assert.Contains("{StaticResource Sp.", controls, StringComparison.Ordinal);
        Assert.Contains("{StaticResource Fs.", controls, StringComparison.Ordinal);
        Assert.Contains("{StaticResource Radius.", controls, StringComparison.Ordinal);
    }

    /// <summary>
    /// 所有 <c>{StaticResource X}</c> 引用都必须有对应定义。
    /// </summary>
    /// <remarks>
    /// 引用了不存在的键，WPF 会在**运行时**抛 XamlParseException ——
    /// 表现是"程序一启动就闪退"，而单元测试与编译都不会报错。
    /// 这类错误在 P4 真的踩到过（当时是类型不匹配：Double 当 Thickness 用），
    /// 所以这里做一次静态清点，把"启动才发现"提前到"提交前"。
    /// </remarks>
    [Fact]
    public void 引用的资源键必须都有定义()
    {
        var defined = new HashSet<string>(StringComparer.Ordinal);

        // 扫整个 Themes 目录而不是写死几个文件：
        // 新增一个资源字典（例如 Shell.xaml）时不需要回来改测试。
        foreach (var file in ThemeFiles())
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"x:Key=""(?<key>[^""]+)"""))
            {
                defined.Add(match.Groups["key"].Value);
            }
        }

        // WPF 自带的类型键（{x:Type Button} 之类）不在我们定义的范围内，跳过
        var referenceRegex = new Regex(@"\{StaticResource\s+(?!\{x:Type)(?<key>[^}]+)\}", RegexOptions.Compiled);

        var problems = new List<string>();
        foreach (var file in AppXamlFiles())
        {
            var text = StripXmlComments(File.ReadAllText(file));
            foreach (Match match in referenceRegex.Matches(text))
            {
                var key = match.Groups["key"].Value.Trim();
                if (!defined.Contains(key))
                {
                    problems.Add($"{Path.GetFileName(file)} 引用了未定义的资源「{key}」");
                }
            }
        }

        Assert.True(
            problems.Count == 0,
            $"发现无效的资源引用（会导致启动闪退）：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 用作 <c>Margin</c>/<c>Padding</c> 的资源必须是 Thickness 而不是 Double。
    /// </summary>
    /// <remarks>
    /// 踩过的坑：<c>Sp.4</c> 是 <c>Double</c>（16），而 <c>Margin</c> 需要 <c>Thickness</c>。
    /// 写成 <c>Margin="{StaticResource Sp.4}"</c> 编译能过、单测也能过，
    /// 但**一启动就抛"16 不是属性 Margin 的有效值"并闪退**。
    /// 方向性间距请用 <c>Sp.All.*</c> / <c>Sp.Left.*</c> 这些 Thickness 令牌。
    /// </remarks>
    [Fact]
    public void 间距属性必须用Thickness令牌而不是Double()
    {
        var tokens = File.ReadAllText(RepoPaths.TokensXaml);
        var doubleKeys = Regex.Matches(tokens, @"<sys:Double\s+x:Key=""(?<key>Sp\.[^""]+)""")
            .Select(m => m.Groups["key"].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(doubleKeys);

        var problems = new List<string>();
        var pattern = new Regex(@"(?<attr>\b(?:Margin|Padding))\s*[=:]\s*""\{StaticResource (?<key>[^}]+)\}""");

        foreach (var file in AppXamlFiles())
        {
            foreach (Match match in pattern.Matches(StripXmlComments(File.ReadAllText(file))))
            {
                var key = match.Groups["key"].Value.Trim();
                if (doubleKeys.Contains(key))
                {
                    problems.Add(
                        $"{Path.GetFileName(file)} 的 {match.Groups["attr"].Value}=\"{{StaticResource {key}}}\" " +
                        $"用了 Double 令牌，{match.Groups["attr"].Value} 需要 Thickness —— 请改用 Sp.All.* / Sp.Left.* 这类令牌");
                }
            }
        }

        Assert.True(problems.Count == 0, $"间距属性类型不匹配（启动会闪退）：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// <c>Width</c> / <c>Height</c> 不得使用 <b>Thickness 令牌</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是上一个坑的**镜像**，同样真实踩过：
    /// <c>Sp.All.4</c> 是 <c>Thickness</c>（"16,16,16,16"），
    /// 而 <c>ColumnDefinition.Width</c> 要的是 <c>GridLength</c>。
    /// 写成 <c>Width="{StaticResource Sp.All.4}"</c> 会抛
    /// <c>ArgumentException: "16,16,16,16" 不是属性 "Width" 的有效值</c>。
    /// </para>
    /// <para>
    /// <b>症状尤其恶劣</b>：编译能过、单测也过，而且它是**页面级**的 ——
    /// 只有切到那一页时才炸。用户看到的是"点某个菜单就闪退"，
    /// 而开发者跑一下默认页什么问题都没有。
    /// </para>
    /// <para>
    /// 想表达"两栏之间留 16 的间隔"应该用 <c>Margin</c>（Thickness 的正确用途），
    /// 而不是插一个宽度为 16 的空白列。
    /// </para>
    /// </remarks>
    [Fact]
    public void 宽高属性不得使用Thickness令牌()
    {
        var tokens = File.ReadAllText(RepoPaths.TokensXaml);
        var thicknessKeys = Regex.Matches(tokens, @"<Thickness\s+x:Key=""(?<key>[^""]+)""")
            .Select(m => m.Groups["key"].Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(thicknessKeys);

        var problems = new List<string>();
        var pattern = new Regex(@"(?<attr>\b(?:Width|Height|MinWidth|MaxWidth|MinHeight|MaxHeight))\s*=\s*""\{StaticResource (?<key>[^}]+)\}""");

        foreach (var file in AppXamlFiles())
        {
            foreach (Match match in pattern.Matches(StripXmlComments(File.ReadAllText(file))))
            {
                var key = match.Groups["key"].Value.Trim();
                if (thicknessKeys.Contains(key))
                {
                    problems.Add(
                        $"{Path.GetFileName(file)} 的 {match.Groups["attr"].Value}=\"{{StaticResource {key}}}\" " +
                        "用了 Thickness 令牌，而该属性要的是数值/GridLength —— " +
                        "间隔请改用 Margin，或换成 Sp.1~Sp.6 这类数值令牌");
                }
            }
        }

        Assert.True(
            problems.Count == 0,
            $"宽高属性类型不匹配（切到该页时会闪退）：\n  {string.Join("\n  ", problems)}");
    }
}

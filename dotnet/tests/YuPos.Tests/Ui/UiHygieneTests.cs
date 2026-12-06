using System.Globalization;
using System.Text.RegularExpressions;

namespace YuPos.Tests.Ui;

/// <summary>
/// 界面静态检查。
///
/// <para>
/// <b>方向已改</b>：早期版本试图把旧版（Electron + CSS）的观感 1:1 搬到 WPF，
/// 结果 1000 多行自定义 ControlTemplate 带来两个问题 ——
/// 写错类型就闪退、手工摆的间距一换分辨率/DPI 就错位。
/// 现在改成**用原生控件**，只保留极少的属性设置（Themes/AppTheme.xaml）。
/// 所以这里守的规则也随之改变。
/// </para>
///
/// <para>四条规则：</para>
/// <list type="number">
///   <item><b>色值只在主题文件里</b>：散落的色值迟早变得五颜六色；</item>
///   <item><b>引用的资源键必须存在</b>：引用不存在的键会在加载时抛异常（闪退）；</item>
///   <item><b>页面不得自定义 ControlTemplate</b>：这是"错位"的根因；
///     现在外观由 HandyControl 提供，更没有理由自己写模板；</item>
///   <item><b>页面不得直接引用 SystemColors</b>：那是"界面跟着系统灰走"的入口，
///     会让新主题在同一屏里出现两套色。</item>
/// </list>
/// </summary>
public class UiHygieneTests
{
    private const string ThemeFileName = "AppTheme.xaml";

    private static string AppRoot => Path.Combine(RepoPaths.Root, "dotnet", "src", "YuPos.App");

    /// <summary>App 项目里的全部 XAML（不含生成目录）</summary>
    internal static IReadOnlyList<string> AppXamlFiles() =>
        [.. Directory
            .EnumerateFiles(AppRoot, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)];

    /// <summary>主题资源字典</summary>
    internal static IReadOnlyList<string> ThemeFiles() =>
        [.. Directory
            .EnumerateFiles(Path.Combine(AppRoot, "Themes"), "*.xaml", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.Ordinal)];

    /// <summary>
    /// 去掉 XML 注释再扫描。
    /// </summary>
    /// <remarks>
    /// 注释里会举例写 <c>{StaticResource ...}</c> 之类的字样，
    /// 不剥掉就会把示例当成真实引用，报出假问题（踩过）。
    /// </remarks>
    internal static string StripXmlComments(string xaml) =>
        Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    [Fact]
    public void 色值只能写在主题文件里()
    {
        var themeFile = Path.GetFullPath(Path.Combine(AppRoot, "Themes", ThemeFileName));
        Assert.True(File.Exists(themeFile), $"主题文件不存在：{themeFile}");

        var problems = new List<string>();
        var hex = new Regex(@"(?<!#)#[0-9a-fA-F]{6,8}\b", RegexOptions.Compiled);

        foreach (var file in AppXamlFiles())
        {
            if (string.Equals(Path.GetFullPath(file), themeFile, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (Match match in hex.Matches(StripXmlComments(File.ReadAllText(file))))
            {
                problems.Add($"{Path.GetFileName(file)} 出现写死的色值 {match.Value}，请放进 {ThemeFileName}");
            }
        }

        Assert.True(problems.Count == 0, $"发现散落的色值：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 所有 <c>{StaticResource X}</c> 引用都必须有定义。
    /// </summary>
    /// <remarks>
    /// 引用了不存在的键，WPF 会在**运行时**抛 XamlParseException，
    /// 表现是"一启动就闪退"，而编译与普通单测都不会报错。
    /// </remarks>
    [Fact]
    public void 引用的资源键必须都有定义()
    {
        var defined = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in ThemeFiles())
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"x:Key=""(?<key>[^""]+)"""))
            {
                defined.Add(match.Groups["key"].Value);
            }
        }

        // WPF 自带的类型键（{x:Type Button} 之类）不在我们定义的范围内，跳过
        var reference = new Regex(@"\{StaticResource\s+(?!\{x:Type)(?<key>[^}]+)\}", RegexOptions.Compiled);

        var problems = new List<string>();
        foreach (var file in AppXamlFiles())
        {
            foreach (Match match in reference.Matches(StripXmlComments(File.ReadAllText(file))))
            {
                var key = match.Groups["key"].Value.Trim();
                if (!defined.Contains(key))
                {
                    problems.Add($"{Path.GetFileName(file)} 引用了未定义的资源「{key}」");
                }
            }
        }

        Assert.True(problems.Count == 0, $"发现无效的资源引用（会导致启动闪退）：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 页面不得自定义 <c>ControlTemplate</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这条是本轮改版的核心约定：<b>外观交给系统默认模板</b>。
    /// 自定义模板要自己摆边框、圆角、内边距、悬停态 ——
    /// 一旦哪个数值不对，轻则错位、重则切页闪退（两种都真实踩过）。
    /// </para>
    /// <para>
    /// 需要统一的地方（字体、点击区域大小）用 <c>Setter</c> 就够了，
    /// 放在 <c>Themes/AppTheme.xaml</c> 里，不要动模板。
    /// </para>
    /// </remarks>
    [Fact]
    public void 页面不得自定义控件模板()
    {
        var problems = new List<string>();

        foreach (var file in AppXamlFiles())
        {
            var text = StripXmlComments(File.ReadAllText(file));
            if (text.Contains("<ControlTemplate", StringComparison.Ordinal))
            {
                problems.Add(Path.GetFileName(file));
            }
        }

        Assert.True(
            problems.Count == 0,
            "以下文件自定义了 ControlTemplate —— 本项目约定用原生控件外观，外观统一请在 " +
            $"{ThemeFileName} 里用 Setter 做：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>主题里也不应出现自定义模板（唯一例外是给它留的口子，目前没有）</summary>
    [Fact]
    public void 主题里也不应有自定义控件模板()
    {
        var problems = ThemeFiles()
            .Where(f => File.ReadAllText(f).Contains("<ControlTemplate", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.True(
            problems.Length == 0,
            $"主题里出现 ControlTemplate：{string.Join("、", problems)}。" +
            "若确实需要，请连本测试与「页面不得自定义控件模板」的说明一起更新 —— 不要悄悄放开。");
    }

    /// <summary>
    /// 主按钮（蓝底白字）**必须自己接管悬停态背景**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// HandyControl 的默认按钮在悬停时把背景换成近白色的「次级面」，
    /// 与主按钮的白字叠在一起 —— 表现是"鼠标一移上去，按钮就变空白"，
    /// 收银员会以为按钮不可点或者程序卡住了。
    /// </para>
    /// <para>
    /// 修法是在 PrimaryButton 里用同级触发器把背景按回更深的蓝。
    /// 这条守住"触发器还在、且确实设了背景"：哪天有人清理样式把它删掉，
    /// 这里会红，而不是等店主打来电话说按钮上的字没了。
    /// </para>
    /// </remarks>
    [Fact]
    public void 主按钮必须自己接管悬停背景()
    {
        var theme = StripXmlComments(
            File.ReadAllText(Path.Combine(AppRoot, "Themes", ThemeFileName)));

        var start = theme.IndexOf("x:Key=\"PrimaryButton\"", StringComparison.Ordinal);
        Assert.True(start > 0, $"{ThemeFileName} 里找不到 PrimaryButton");

        var end = theme.IndexOf("</Style>", start, StringComparison.Ordinal);
        Assert.True(end > start, "PrimaryButton 样式没有正常结束");

        var body = theme[start..end];

        Assert.Contains("Property=\"IsMouseOver\"", body, StringComparison.Ordinal);
        Assert.Contains("Property=\"Background\"", body, StringComparison.Ordinal);
        Assert.Contains("AccentHover", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// 开台人数快选必须是 <b>4×4</b>：首格「不限」，其余 1~15。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 16 个位置 = 4 列 × 4 行，所以「不限」占掉一格之后正好是 1~15。
    /// 这不是巧合而是需求：多一个少一个都会让网格错位，
    /// 或者出现"第 16 格是空的"这种一眼就不对的东西。
    /// </para>
    /// <para>
    /// 也守住「不限」必须是<b>第一格</b>：它在 1 左边意味着"不填人数"，
    /// 混在数字中间容易被当成第 16 个人数。
    /// </para>
    /// </remarks>
    [Fact]
    public void 开台人数快选是四乘四且首格为不限()
    {
        var file = Path.Combine(AppRoot, "Views", "PeopleCountDialog.xaml");
        Assert.True(File.Exists(file), $"找不到开台人数对话框：{file}");

        var text = StripXmlComments(File.ReadAllText(file));

        Assert.Contains("<UniformGrid", text, StringComparison.Ordinal);
        Assert.Contains("Columns=\"4\"", text, StringComparison.Ordinal);
        Assert.Contains("Rows=\"4\"", text, StringComparison.Ordinal);

        var quick = Regex.Matches(text, @"Click=""OnQuickPick""[^/>]*Tag=""(?<n>\d+)""");
        var numbers = quick
            .Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(Enumerable.Range(1, 15), numbers);

        // 「不限」在第一格
        var unlimitedAt = text.IndexOf("Click=\"OnUnlimited\"", StringComparison.Ordinal);
        var firstNumberAt = text.IndexOf("Click=\"OnQuickPick\"", StringComparison.Ordinal);

        Assert.True(unlimitedAt > 0, "没有「不限」这一格");
        Assert.True(unlimitedAt < firstNumberAt, "「不限」必须是第一格（在 1 的左边）");
        Assert.Contains("Content=\"不限\"", text, StringComparison.Ordinal);

        // 15 个数字 + 不限 = 16 格，正好填满 4×4
        Assert.Equal(16, text.Split("Click=\"OnQuickPick\"", StringSplitOptions.None).Length - 1
            + (text.Split("Click=\"OnUnlimited\"", StringSplitOptions.None).Length - 1));
    }

    /// <summary>
    /// 页面不得直接引用 <c>SystemColors</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这条是界面上"系统灰"的闸门。旧版散落了 44 处
    /// <c>SystemColors.ControlDarkBrush</c> 之类，后果是：同一屏里
    /// 一半是我们调过的主题色、一半是跟着 Windows 主题走的灰，
    /// 深浅永远对不上；换了 Windows 主题（或对方开了深色模式）更是直接翻车。
    /// </para>
    /// <para>
    /// 现在这些位置一律用令牌：<c>Line</c>（分割线/边框）、
    /// <c>LineStrong</c>（可拖动的分隔条）、<c>Canvas</c>（页面底）、
    /// <c>Surface</c> / <c>SurfaceAlt</c>（面）。
    /// </para>
    /// </remarks>
    [Fact]
    public void 页面不得直接引用系统色()
    {
        var problems = new List<string>();

        foreach (var file in AppXamlFiles())
        {
            var text = StripXmlComments(File.ReadAllText(file));
            var hits = Regex.Matches(text, @"SystemColors\.[A-Za-z]+").Count;

            if (hits > 0)
            {
                problems.Add($"{Path.GetFileName(file)} 引用了 {hits} 处 SystemColors");
            }
        }

        Assert.True(
            problems.Count == 0,
            "以下文件直接引用了 SystemColors —— 请改用 AppTheme.xaml 里的令牌" +
            "（Line / LineStrong / Canvas / Surface / SurfaceAlt）：\n  " +
            string.Join("\n  ", problems));
    }

    /// <summary>
    /// **隐式样式必须 BasedOn 库的隐式样式**（除基类型 <c>Control</c> 外）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 隐式样式（不带 <c>x:Key</c>）在同一个类型上只能生效一个。
    /// 我们自己写一份 <c>TargetType="DataGrid"</c> 却没 <c>BasedOn</c>，
    /// 等于把 HandyControl 那份**整份扔掉** —— 表现是
    /// "按钮、输入框是库的观感，表格还是旧观感"，同一屏两套外观。
    /// 这个 bug 在引入 HandyControl 的改造里真实发生过（DataGrid），
    /// 所以加这条守卫。
    /// </para>
    /// <para>
    /// <b>为什么 <c>Control</c> 例外</b>：WPF 按**精确类型**匹配隐式样式，
    /// <c>TargetType="Control"</c> 不会替换任何具体控件（Button/TextBox…）的样式，
    /// 它只是给所有控件加一层可继承属性（字体等）。这是本项目唯一的例外。
    /// </para>
    /// <para>
    /// <b>匹配写法要带 <c>[\s&gt;]</c></b>：只写 <c>&lt;Style\b</c> 会把
    /// <c>&lt;Style.Triggers&gt;</c> 也当成样式开头，于是给样式加触发器
    /// 反而被这条守卫拦下（真的发生过）。
    /// </para>
    /// </remarks>
    [Fact]
    public void 隐式样式必须继承库的样式()
    {
        var problems = new List<string>();

        foreach (var file in ThemeFiles())
        {
            var text = StripXmlComments(File.ReadAllText(file));

            foreach (Match match in Regex.Matches(text, @"<Style[\s>][^>]*>", RegexOptions.Singleline))
            {
                var tag = match.Value;

                var hasKey = Regex.IsMatch(tag, @"x:Key\s*=");
                var hasBasedOn = Regex.IsMatch(tag, @"BasedOn\s*=");
                var target = Regex.Match(tag, @"TargetType\s*=\s*""([^""]+)""").Groups[1].Value;

                if (hasKey || hasBasedOn)
                {
                    continue;
                }

                if (string.Equals(target, "Control", StringComparison.Ordinal))
                {
                    continue;
                }

                problems.Add($"{Path.GetFileName(file)}：隐式样式 TargetType=\"{target}\" 没有 BasedOn");
            }
        }

        Assert.True(
            problems.Count == 0,
            "以下隐式样式会**整份盖掉** HandyControl 的控件外观 —— " +
            "请加 BasedOn=\"{StaticResource {x:Type 该类型}}\"，只补行为 setter：\n  " +
            string.Join("\n  ", problems));
    }

    /// <summary>
    /// **确认类弹窗必须显式指定默认按钮**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原生 MessageBox 的默认按钮随 Windows 版本变，HandyControl 的也有自己的默认。
    /// 不写死就出现"误按回车等于确认"——收款、删除菜品、清空订单这些
    /// 都在这条线上，代价是把钱点错或把数据删掉。
    /// </para>
    /// <para>
    /// 实际发生过：收款确认与退菜确认在同一文件里，一个写了 <c>MessageBoxResult.Cancel</c>、
    /// 一个没写。所以这条守卫按"<c>OKCancel</c> 必须配 <c>MessageBoxResult</c>"来查。
    /// </para>
    /// </remarks>
    [Fact]
    public void 确认类弹窗必须指定默认按钮()
    {
        var problems = new List<string>();

        foreach (var file in AppCodeFiles())
        {
            var text = File.ReadAllText(file);

            foreach (Match match in Regex.Matches(text, @"MessageBox\.Show\s*\("))
            {
                // 只取**实参**（括号配对到收尾），不能取到后面那句
                // `!= MessageBoxResult.OK` —— 那是判断，不是默认按钮（踩过：
                // 最早按固定字宽截窗口，结果永远能匹配到，守卫等于没写）
                var open = match.Index + match.Length - 1;
                var args = ArgumentsOf(text, open);

                if (args is null)
                {
                    continue;
                }

                if (!args.Contains("MessageBoxButton.OKCancel", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!Regex.IsMatch(args, @"MessageBoxResult\.(OK|Cancel|Yes|No)"))
                {
                    problems.Add($"{Path.GetFileName(file)}：OKCancel 弹窗没指定默认按钮");
                }
            }
        }

        Assert.True(
            problems.Count == 0,
            "以下确认弹窗没显式指定默认按钮 —— 请补 MessageBoxResult.Cancel" +
            "（删除/收款这类操作，误按回车不能等于确认）：\n  " +
            string.Join("\n  ", problems));
    }

    /// <summary>
    /// 取出从 <paramref name="openParen"/> 起、括号配对内的实参文本。
    /// </summary>
    /// <remarks>
    /// 字符串字面量里的括号不参与配对（弹窗文案里有「（）」），
    /// 所以扫描时跳过引号内部。
    /// </remarks>
    private static string? ArgumentsOf(string text, int openParen)
    {
        var depth = 0;
        var inString = false;
        var inChar = false;

        for (var i = openParen; i < text.Length; i++)
        {
            var c = text[i];

            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '\'')
                {
                    inChar = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '\'':
                    inChar = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    if (depth == 0)
                    {
                        return text[(openParen + 1)..i];
                    }

                    break;
                default:
                    break;
            }
        }

        return null;
    }

    /// <summary>App 项目里的全部 C#（不含生成目录）</summary>
    private static IReadOnlyList<string> AppCodeFiles() =>
        [.. Directory
            .EnumerateFiles(AppRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)];
}

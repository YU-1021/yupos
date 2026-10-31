using System.Text.RegularExpressions;

namespace YuPos.Tests.Ui;

/// <summary>
/// 样式继承关系检查。
///
/// <para>
/// <b>为什么守这条</b>：WPF 的 <c>Style.BasedOn</c> 要求基样式的
/// <c>TargetType</c> 是派生样式 <c>TargetType</c> 的**基类**（或同一类型）。
/// 写成不相关的两个类型时：编译能过、普通单测也能过，
/// 但样式第一次封装（<c>Seal</c>）时抛
/// 「只能根据派生自 X 的目标类型的 Style」，<b>表现为启动即闪退</b>。
/// </para>
///
/// <para>
/// 本项目真实踩过：<c>Field.PasswordBox</c> 曾基于 <c>Field.TextBox</c>，
/// 而 <c>TextBox</c> 与 <c>PasswordBox</c> 在类型层次上互不相关。
/// </para>
///
/// <para>
/// 现在改用原生控件外观、默认不再有 <c>BasedOn</c> 链，
/// 但这条守卫仍然保留：<b>将来一旦有人加 BasedOn，它就会看着</b>。
/// 表里缺的类型会让测试明确报错，而不是静默放过。
/// </para>
/// </summary>
public class StyleInheritanceTests
{
    /// <summary>WPF 类型的直接基类（本项目 XAML 里可能用到的 TargetType）</summary>
    private static readonly Dictionary<string, string> DirectBase = new(StringComparer.Ordinal)
    {
        ["Control"] = "FrameworkElement",
        ["FrameworkElement"] = "UIElement",
        ["UIElement"] = "DependencyObject",
        ["DependencyObject"] = "DispatcherObject",
        ["DispatcherObject"] = "Object",
        ["Object"] = "Object",

        ["ContentControl"] = "Control",
        ["UserControl"] = "ContentControl",
        ["Window"] = "ContentControl",
        ["ScrollViewer"] = "ContentControl",
        ["HeaderedContentControl"] = "ContentControl",
        ["Expander"] = "HeaderedContentControl",
        ["GroupBox"] = "HeaderedContentControl",
        ["ListBoxItem"] = "ContentControl",
        ["DataGridCell"] = "ContentControl",

        ["ButtonBase"] = "ContentControl",
        ["Button"] = "ButtonBase",
        ["ToggleButton"] = "ButtonBase",
        ["RadioButton"] = "ToggleButton",
        ["CheckBox"] = "ToggleButton",
        ["DataGridColumnHeader"] = "ButtonBase",

        ["ItemsControl"] = "Control",
        ["Selector"] = "ItemsControl",
        ["ListBox"] = "Selector",
        ["ComboBox"] = "Selector",
        ["MultiSelector"] = "Selector",
        ["DataGrid"] = "MultiSelector",
        ["DataGridRow"] = "Control",
        ["ContextMenu"] = "Control",

        // TextBox 与 PasswordBox 互不相关 —— 这是本测试存在的理由
        ["TextBoxBase"] = "Control",
        ["TextBox"] = "TextBoxBase",
        ["PasswordBox"] = "Control",
        ["TextBlock"] = "FrameworkElement",
        ["Label"] = "ContentControl",
        ["Border"] = "Decorator",
        ["Decorator"] = "FrameworkElement",
        ["Panel"] = "FrameworkElement",
        ["Grid"] = "Panel",
        ["StackPanel"] = "Panel",
        ["WrapPanel"] = "Panel",
        ["DockPanel"] = "Panel",
        ["UniformGrid"] = "Panel",
        ["Viewbox"] = "Decorator",
        ["ProgressBar"] = "Control",
        ["Separator"] = "Control",
        ["StatusBar"] = "ItemsControl",
        ["ToolBar"] = "Control",
        ["Menu"] = "Control",
        ["MenuItem"] = "HeaderedItemsControl",
        ["HeaderedItemsControl"] = "ItemsControl",
        ["TabControl"] = "Selector",
        ["GridSplitter"] = "Control"
    };

    private static bool IsBaseOfOrSame(string candidate, string derived)
    {
        var current = derived;
        var guard = 0;

        while (guard++ < 64)
        {
            if (string.Equals(current, candidate, StringComparison.Ordinal))
            {
                return true;
            }

            if (!DirectBase.TryGetValue(current, out var next))
            {
                throw new InvalidOperationException(
                    $"样式继承表缺少类型「{current}」，请补到 StyleInheritanceTests.DirectBase 里");
            }

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                return false;
            }

            current = next;
        }

        throw new InvalidOperationException($"类型继承链出现过深或成环：{derived}");
    }

    private static List<(string Key, string Target, string? BasedOn)> ReadStyles()
    {
        var result = new List<(string, string, string?)>();
        var styleRegex = new Regex(@"<Style\b(?<attrs>[^>]*)>", RegexOptions.Singleline);

        foreach (var file in UiHygieneTests.ThemeFiles())
        {
            var text = UiHygieneTests.StripXmlComments(File.ReadAllText(file));

            foreach (Match match in styleRegex.Matches(text))
            {
                var attrs = match.Groups["attrs"].Value;

                var key = Regex.Match(attrs, @"x:Key=""(?<v>[^""]+)""").Groups["v"].Value;
                var target = Regex.Match(attrs, @"TargetType=""(?<v>[^""]+)""").Groups["v"].Value;
                var basedOn = Regex.Match(attrs, @"BasedOn=""\{StaticResource (?<v>[^}]+)\}""").Groups["v"].Value;

                if (target.Length == 0)
                {
                    continue;
                }

                target = Regex.Match(target, @"(?:x:Type\s+)?(?<v>[\w:]+)$").Groups["v"].Value;

                result.Add((key.Length > 0 ? key : $"<implicit {target}>", target, basedOn.Length == 0 ? null : basedOn));
            }
        }

        return result;
    }

    [Fact]
    public void 样式的BasedOn必须是目标类型的基类()
    {
        var styles = ReadStyles();
        Assert.NotEmpty(styles);

        var byKey = styles
            .GroupBy(s => s.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var problems = new List<string>();

        foreach (var (key, target, basedOn) in styles)
        {
            // BasedOn="{StaticResource {x:Type Button}}" 这类"基于隐式样式"的写法
            // 不在本检查范围内（它的键不是字符串资源）
            if (basedOn is null || basedOn.StartsWith('{'))
            {
                continue;
            }

            if (!byKey.TryGetValue(basedOn, out var baseStyle))
            {
                problems.Add($"{key}：BasedOn 指向的「{basedOn}」不是本项目的样式资源");
                continue;
            }

            if (!IsBaseOfOrSame(baseStyle.Target, target))
            {
                problems.Add(
                    $"{key}（TargetType={target}）的 BasedOn「{basedOn}」TargetType={baseStyle.Target}，" +
                    $"而 {baseStyle.Target} 不是 {target} 的基类 —— 启动时会闪退");
            }
        }

        Assert.True(
            problems.Count == 0,
            $"样式的 BasedOn 关系非法（这类错误编译与普通单测都发现不了，只在启动时炸）：\n  {string.Join("\n  ", problems)}");
    }
}

using System.Text.RegularExpressions;

namespace YuPos.Tests.Ui;

/// <summary>
/// 样式继承关系检查。
///
/// <para>
/// <b>为什么要专门守这条</b>：WPF 的 <c>Style.BasedOn</c> 要求基样式的
/// <c>TargetType</c> 是派生样式 <c>TargetType</c> 的**基类**（或同一个类型）。
/// 写成不相关的两个类型时：
/// </para>
/// <list type="bullet">
///   <item>编译**能过**；</item>
///   <item>单元测试**也过**（不加载 WPF 资源）；</item>
///   <item>但样式第一次被封装（<c>Seal</c>）时抛
///     「只能根据派生自 X 的目标类型的 Style」，<b>表现为启动即闪退</b>。</item>
/// </list>
///
/// <para>
/// 这个坑真实踩过：<c>Field.PasswordBox</c> 基于 <c>Field.TextBox</c>，
/// 而 <c>TextBox</c> 与 <c>PasswordBox</c> 在类型层次上互不相关。
/// 修法是抽出共同基类 <c>Field.Base</c>（TargetType 为 <c>Control</c>）。
/// </para>
///
/// <para>
/// 表里只列本项目实际用到的类型；<b>缺失的类型会让测试明确报错</b>而不是静默放过，
/// 这样新增控件时会有人来补表，而不是悄悄失去保护。
/// </para>
/// </summary>
public class StyleInheritanceTests
{
    /// <summary>WPF 类型的直接基类（只列本项目 XAML 里出现过的 TargetType 及其祖先链）</summary>
    private static readonly Dictionary<string, string> DirectBase = new(StringComparer.Ordinal)
    {
        // 依赖对象与可视树主干
        ["Control"] = "FrameworkElement",
        ["FrameworkElement"] = "UIElement",
        ["UIElement"] = "DependencyObject",
        ["DependencyObject"] = "DispatcherObject",
        ["DispatcherObject"] = "Object",

        // 内容类
        ["ContentControl"] = "Control",
        ["UserControl"] = "ContentControl",
        ["Window"] = "ContentControl",
        ["ScrollViewer"] = "ContentControl",
        ["HeaderedContentControl"] = "ContentControl",
        ["Expander"] = "HeaderedContentControl",
        ["ListBoxItem"] = "ContentControl",
        ["DataGridCell"] = "ContentControl",

        // 按钮族
        ["ButtonBase"] = "ContentControl",
        ["Button"] = "ButtonBase",
        ["ToggleButton"] = "ButtonBase",
        ["RadioButton"] = "ToggleButton",
        ["CheckBox"] = "ToggleButton",
        ["DataGridColumnHeader"] = "ButtonBase",

        // 列表族
        ["ItemsControl"] = "Control",
        ["Selector"] = "ItemsControl",
        ["ListBox"] = "Selector",
        ["ComboBox"] = "Selector",
        ["MultiSelector"] = "Selector",
        ["DataGrid"] = "MultiSelector",
        ["DataGridRow"] = "Control",

        // 文本输入族：**TextBox 与 PasswordBox 互不相关**，这是本测试存在的理由
        ["TextBoxBase"] = "Control",
        ["TextBox"] = "TextBoxBase",
        ["PasswordBox"] = "Control",
        ["TextBlock"] = "FrameworkElement",

        // 形状与装饰
        ["Shape"] = "FrameworkElement",
        ["Ellipse"] = "Shape",
        ["Rectangle"] = "Shape",
        ["Decorator"] = "FrameworkElement",
        ["Border"] = "Decorator",
        ["Panel"] = "FrameworkElement",
        ["Grid"] = "Panel",
        ["StackPanel"] = "Panel",
        ["WrapPanel"] = "Panel",
        ["DockPanel"] = "Panel",

        ["Object"] = "Object"
    };

    /// <summary>是否是同一个类型，或 <paramref name="candidate"/> 是 <paramref name="derived"/> 的祖先</summary>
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
                // 表里没有 → 明确报错，避免"静默失去保护"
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

    /// <summary>收集样式：x:Key → (TargetType, BasedOn)</summary>
    private static List<(string Key, string Target, string? BasedOn)> ReadStyles()
    {
        var result = new List<(string, string, string?)>();
        var styleRegex = new Regex(
            @"<Style\b(?<attrs>[^>]*)>",
            RegexOptions.Singleline);

        foreach (var file in UiHygieneTests.ThemeFilesPublic())
        {
            // 注释掉的样式不算
            var text = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", string.Empty, RegexOptions.Singleline);

            foreach (Match match in styleRegex.Matches(text))
            {
                var attrs = match.Groups["attrs"].Value;

                var key = Regex.Match(attrs, @"x:Key=""(?<v>[^""]+)""").Groups["v"].Value;
                var target = Regex.Match(attrs, @"TargetType=""(?<v>[^""]+)""").Groups["v"].Value;
                var basedOn = Regex.Match(attrs, @"BasedOn=""\{StaticResource (?<v>[^}]+)\}""").Groups["v"].Value;

                if (target.Length == 0)
                {
                    // 隐式样式（无 x:Key）用 TargetType 当标识
                    key = target.Length > 0 ? $"<implicit {target}>" : string.Empty;
                }

                if (target.Length == 0)
                {
                    continue;
                }

                // 形如 {x:Type Button} 的 TargetType 取类型名
                target = Regex.Match(target, @"(?:x:Type\s+)?(?<v>[\w:]+)$").Groups["v"].Value;

                result.Add((key, target, basedOn.Length == 0 ? null : basedOn));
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
            .Where(s => s.Key.Length > 0)
            .GroupBy(s => s.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var problems = new List<string>();

        foreach (var (key, target, basedOn) in styles)
        {
            if (basedOn is null)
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
            $"样式的 BasedOn 关系非法（这类错误编译与单测都发现不了，只在启动时炸）：\n  {string.Join("\n  ", problems)}");
    }

    /// <summary>
    /// 输入类控件的公共样式必须挂在共同基类上。
    /// </summary>
    /// <remarks>
    /// 这条把踩过的坑写成断言：<c>TextBox</c> 与 <c>PasswordBox</c> 互不相关，
    /// 两者的公共样式只能落在 <c>Control</c> 上。
    /// </remarks>
    [Fact]
    public void 输入类公共样式必须挂在Control上()
    {
        var styles = ReadStyles();
        var baseStyle = styles.FirstOrDefault(s => s.Key == "Field.Base");

        Assert.True(baseStyle.Target == "Control", "Field.Base 的 TargetType 必须是 Control");

        foreach (var key in new[] { "Field.TextBox", "Field.PasswordBox" })
        {
            var style = styles.FirstOrDefault(s => s.Key == key);
            Assert.True(style.Key == key, $"缺少样式 {key}");
            Assert.Equal("Field.Base", style.BasedOn);
        }
    }
}

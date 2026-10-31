using System.Windows;
using System.Windows.Controls;

namespace YuPos.App.Controls;

/// <summary>
/// 统一的四段式页面骨架：<b>页头 → 工具条 → 主内容 → 操作条</b>。
///
/// <para>
/// <b>为什么强制四段</b>：旧版每个页面自己决定"标题放哪、按钮放哪、筛选放哪"，
/// 结果切页面时眼睛要重新找位置。固定四段之后，
/// 收银员形成肌肉记忆：筛选永远在第二行、主操作永远在右下角。
/// </para>
///
/// <para>各段职责（写页面时按这个分工，不要混）：</para>
/// <list type="bullet">
///   <item><b>页头</b>：标题 + 上下文（桌号、单号、状态标签）。不放按钮。</item>
///   <item><b>工具条</b>：筛选、搜索、刷新、批量动作。</item>
///   <item><b>主内容</b>：表格 / 表单 / 工作台，占据剩余全部高度。</item>
///   <item><b>操作条</b>：页面主操作，靠右下角。<b>整页只应有一个主色按钮</b>。</item>
/// </list>
///
/// <para>
/// 空段会自动折叠（不占高度），所以简单页面只填主内容也不会留空隙。
/// </para>
/// </summary>
public partial class PageLayout : UserControl
{
    public static readonly DependencyProperty HeaderContentProperty = DependencyProperty.Register(
        nameof(HeaderContent), typeof(object), typeof(PageLayout), new PropertyMetadata(null));

    public static readonly DependencyProperty ToolbarContentProperty = DependencyProperty.Register(
        nameof(ToolbarContent), typeof(object), typeof(PageLayout), new PropertyMetadata(null));

    public static readonly DependencyProperty ActionsContentProperty = DependencyProperty.Register(
        nameof(ActionsContent), typeof(object), typeof(PageLayout), new PropertyMetadata(null));

    public PageLayout()
    {
        InitializeComponent();
    }

    /// <summary>页头：标题与上下文</summary>
    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }

    /// <summary>工具条：筛选、搜索、刷新</summary>
    public object? ToolbarContent
    {
        get => GetValue(ToolbarContentProperty);
        set => SetValue(ToolbarContentProperty, value);
    }

    /// <summary>操作条：页面主操作（放右下角）</summary>
    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }
}

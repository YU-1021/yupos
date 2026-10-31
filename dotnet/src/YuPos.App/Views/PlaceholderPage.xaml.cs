using System.Windows.Controls;

namespace YuPos.App.Views;

/// <summary>
/// 尚未实现的页面占位。
/// </summary>
/// <remarks>
/// 明确告诉使用者"这一页还没做"，而不是给一片空白 ——
/// 空白会被当成"点坏了"或"程序卡住"，反而增加沟通成本。
/// </remarks>
public partial class PlaceholderPage : UserControl
{
    public PlaceholderPage(string title)
    {
        InitializeComponent();

        Title = title;
        Message = $"「{title}」还没做";

        DataContext = this;
    }

    public string Title { get; }

    public string Message { get; }
}

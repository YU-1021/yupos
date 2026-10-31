using System.Windows;

namespace YuPos.App;

/// <summary>
/// 主窗口。P0 阶段只是能跑起来的骨架，
/// P4 会用统一的四段式页面框架（页头 / 工具条 / 主内容 / 操作条）替换它。
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }
}

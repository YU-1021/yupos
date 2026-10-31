using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace YuPos.App.Views;

/// <summary>
/// 开台时问人数。
/// </summary>
/// <remarks>
/// 用独立窗口而不是系统输入框：系统输入框外观不统一、也不走我们的校验。
/// 常见人数（1~6）给了快捷按钮 —— 大排档一桌常是 2~4 人，省下的敲键盘时间累积可观。
/// </remarks>
public partial class PeopleCountDialog : Window
{
    public PeopleCountDialog(string tableName)
    {
        InitializeComponent();

        TableText.Text = $"{tableName} 开台";
        CountInput.SelectAll();
        CountInput.Focus();
    }

    /// <summary>确认后的人数（>=1）</summary>
    public long PeopleCount { get; private set; }

    private void OnQuickPick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value })
        {
            CountInput.Text = value;
            CountInput.CaretIndex = CountInput.Text.Length;
        }
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(CountInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            || count < 1)
        {
            ErrorText.Text = "请输入 1 以上的整数";
            ErrorText.Visibility = Visibility.Visible;
            CountInput.SelectAll();
            CountInput.Focus();
            return;
        }

        if (count > 99)
        {
            ErrorText.Text = "人数看起来不对（最多 99）";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        PeopleCount = count;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}

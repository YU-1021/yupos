using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace YuPos.App.Views;

/// <summary>
/// 开台时问人数。
/// </summary>
/// <remarks>
/// <para>
/// 用独立窗口而不是系统输入框：系统输入框外观不统一、也不走我们的校验。
/// </para>
/// <para>
/// 常见人数给成 4×4 的快捷格（1~15 加一个「不限」）：大排档一桌常是 2~4 人，
/// 大桌十来个人，点一下比敲键盘快得多 —— 忙的时候这一下一天要重复几十次。
/// </para>
/// <para>
/// <b>「不限」= 人数记 0</b>，不是"最多 15 人"的意思：0 是领域里既有的"未填"值
/// （<see cref="YuPos.Domain.Orders.DraftCart.PeopleCount"/>），
/// 小票模板按 &gt; 0 才打印人数行，所以选「不限」就是"这张单不记人数"。
/// 超过 15 人的大桌照旧在输入框里直接敲数字。
/// </para>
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

    /// <summary>确认后的人数（<b>0 表示不限/未填</b>）</summary>
    public long PeopleCount { get; private set; }

    private void OnQuickPick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string value })
        {
            CountInput.Text = value;
            CountInput.CaretIndex = CountInput.Text.Length;
        }
    }

    /// <summary>
    /// 「不限」：人数记 0，直接开台。
    /// </summary>
    /// <remarks>
    /// 不填进输入框再等人按「开台」：输入框里放个 0 会跟校验打架
    /// （"请输入 1 以上的整数"），而且多按一次没有任何信息量。
    /// </remarks>
    private void OnUnlimited(object sender, RoutedEventArgs e)
    {
        PeopleCount = 0;
        DialogResult = true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(CountInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
            || count < 1)
        {
            ErrorText.Text = "请输入 1 以上的整数（不记人数请点「不限」）";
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

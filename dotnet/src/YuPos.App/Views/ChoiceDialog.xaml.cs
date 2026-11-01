using System.Windows;

namespace YuPos.App.Views;

/// <summary>
/// 从若干选项里挑一个。
/// </summary>
/// <remarks>
/// 双击也能确定 —— 选项多的时候（比如十几个分类）双击比"点一下再点确定"顺手。
/// </remarks>
public partial class ChoiceDialog : Window
{
    public ChoiceDialog(string title, string label, IReadOnlyList<(long Id, string Name)> options)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;

        OptionList.ItemsSource = options.Select(o => new Option(o.Id, o.Name)).ToArray();

        if (OptionList.Items.Count > 0)
        {
            OptionList.SelectedIndex = 0;
        }

        Loaded += (_, _) => OptionList.Focus();
    }

    /// <summary>选中项的 id（未选时为 null）</summary>
    public long? SelectedId => (OptionList.SelectedItem as Option)?.Id;

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (SelectedId is null)
        {
            return;
        }

        DialogResult = true;
    }

    private void OnDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => OnConfirm(sender, e);

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>一个选项</summary>
    public sealed record Option(long Id, string Display);
}

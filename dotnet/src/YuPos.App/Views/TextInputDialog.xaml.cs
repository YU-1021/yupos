using System.Windows;

namespace YuPos.App.Views;

/// <summary>问一句文本。取消时 <see cref="Window.DialogResult"/> 为 false。</summary>
public partial class TextInputDialog : Window
{
    public TextInputDialog(string title, string label, string initial = "", bool required = true)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        ValueBox.Text = initial;
        IsRequired = required;

        Loaded += (_, _) =>
        {
            ValueBox.SelectAll();
            ValueBox.Focus();
        };
    }

    /// <summary>是否必须填（空值时报错让用户改，而不是悄悄存个空名）</summary>
    public bool IsRequired { get; }

    /// <summary>确定后的文本（已去首尾空格）</summary>
    public string Value => ValueBox.Text.Trim();

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (IsRequired && Value.Length == 0)
        {
            ErrorText.Text = "不能为空";
            ErrorText.Visibility = Visibility.Visible;
            ValueBox.Focus();
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}

using System.Windows;
using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.Domain;

namespace YuPos.App.Views;

/// <summary>
/// 登录门：只问一个店铺口令。
///
/// <para>
/// <b>没设口令时直接放行</b>（口令框也会藏起来）：
/// 单人小店开机就该直接进，不该被一个从没设过的口令挡在门外 ——
/// 真有这种状态的话，店主自己也解不开。
/// </para>
/// </summary>
public partial class LoginPage : UserControl
{
    private AppServices? _services;

    public LoginPage()
    {
        InitializeComponent();
    }

    public LoginPage(AppServices services)
        : this() => Attach(services);

    /// <summary>登录成功（MainWindow 据此收起登录门）</summary>
    public event Action? SignedIn;

    /// <summary>接上服务（同一实例可复用：登出后回到这一页）</summary>
    public void Attach(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Reset();
    }

    /// <summary>按当前配置刷新外观（换店名、改了口令之后调用）</summary>
    public void Reset()
    {
        HideError();

        if (_services is null)
        {
            return;
        }

        ShopNameText.Text = _services.Settings.App.ShopName;

        var hasPassword = _services.Session.HasPassword;

        SubtitleText.Text = hasPassword ? "输入口令进入" : "开机直接进入";
        PasswordArea.Visibility = hasPassword ? Visibility.Visible : Visibility.Collapsed;
        PasswordInput.Clear();

        // 免口令时按钮文案说清"直接进"，否则会让人以为漏填了什么
        SignInButton.Content = hasPassword ? "进入" : "直接进入";

        if (!hasPassword)
        {
            // 免口令：不用点，直接放行
            SignIn();
        }
        else
        {
            PasswordInput.Focus();
        }
    }

    private void OnSignIn(object sender, RoutedEventArgs e) => SignIn();

    private void SignIn()
    {
        if (_services is null)
        {
            return;
        }

        try
        {
            _services.Session.SignIn(PasswordInput.Password);
            HideError();
            SignedIn?.Invoke();
        }
        catch (DomainException ex)
        {
            ShowError(ex.Message);
            PasswordInput.SelectAll();
            PasswordInput.Focus();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorText.Visibility = Visibility.Collapsed;
}

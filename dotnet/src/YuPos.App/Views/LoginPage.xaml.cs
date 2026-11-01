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

    /// <summary>
    /// 把登录门准备成"可以让人进来"的样子（换店名、清口令框、按是否设口令调整外观）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>免口令时自动放行，但只在"还没登录"时放行</b>。
    /// 这里不加这个判断会造成无限递归 ——
    /// 外层的 <c>SignedIn</c> 处理里如果又调 <c>Reset()</c>，
    /// 就会"进 → 重置 → 又自动进 → 又重置"，直接栈溢出把程序打崩
    /// （用户报的"点切换操作员再进就崩"就是这个）。
    /// </para>
    /// </remarks>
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

        if (hasPassword)
        {
            PasswordInput.Focus();
            return;
        }

        if (!_services.Session.IsSignedIn)
        {
            SignIn();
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

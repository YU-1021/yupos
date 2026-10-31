using System.Windows;
using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.Data.Security;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.App.Views;

/// <summary>
/// 登录门：选操作员 + 输口令。
/// </summary>
/// <remarks>
/// <para>
/// 服务由外壳注入（<see cref="Attach"/>）：外壳知道服务，登录页只负责交互。
/// 用无参构造是因为 XAML 里是直接声明这个控件的。
/// </para>
/// <para>
/// <b>没设口令的操作员直接进</b>：单店常见，也符合旧版行为。
/// 设了口令的必须输对 —— 校验走 <see cref="PasswordHasher"/>，
/// 与旧版共用同一批 <c>scrypt$salt$hash</c>。
/// </para>
/// </remarks>
public partial class LoginPage : UserControl
{
    private AppServices? _services;
    private IReadOnlyList<OperatorView> _operators = [];
    private OperatorView? _selected;

    public LoginPage()
    {
        InitializeComponent();
    }

    /// <summary>带服务的构造（外壳用这个）</summary>
    public LoginPage(AppServices services)
        : this()
    {
        Attach(services);
    }

    /// <summary>登录成功（外壳据此切到默认页）</summary>
    public event Action? SignedIn;

    /// <summary>注入服务并加载操作员列表</summary>
    public void Attach(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _services = services;
        ShopNameText.Text = services.Settings.App.ShopName;
        Reload();
    }

    /// <summary>重新加载操作员列表并清空口令与错误提示</summary>
    public void Reload()
    {
        if (_services is null)
        {
            return;
        }

        _operators = _services.Session.AvailableOperators()
            .Select(op => new OperatorView(
                op.Id,
                op.Name,
                OperatorRoleText.Of(op.Role),
                PasswordHasher.HasPassword(op.PwdHash)))
            .ToArray();

        OperatorList.ItemsSource = _operators;
        OperatorList.SelectedIndex = _operators.Count > 0 ? 0 : -1;

        Reset();
    }

    /// <summary>清空口令与错误提示</summary>
    public void Reset()
    {
        PasswordInput.Clear();
        HideError();

        // 只有一个操作员且没设口令时直接进 —— 单店"开机即用"的常见情形，
        // 每次都让人点一下"进入"没有意义
        if (_operators.Count == 1 && !_operators[0].HasPassword && _services is not null)
        {
            SignIn();
        }
    }

    private void OnOperatorChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = OperatorList.SelectedItem as OperatorView;

        PasswordArea.Visibility = _selected?.HasPassword == true ? Visibility.Visible : Visibility.Collapsed;
        HideError();

        if (_selected?.HasPassword == true)
        {
            PasswordInput.Focus();
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => HideError();

    private void OnSignIn(object sender, RoutedEventArgs e) => SignIn();

    private void SignIn()
    {
        if (_services is null || _selected is null)
        {
            ShowError("请先选择操作员");
            return;
        }

        try
        {
            _services.Session.SignIn(_selected.Id, PasswordInput.Password);
            HideError();
            SignedIn?.Invoke();
        }
        catch (DomainException ex)
        {
            // 领域层给的文案已经能直接给收银员看（"口令不正确" / "已停用"）
            ShowError(ex.Message);
            PasswordInput.Clear();
            PasswordInput.Focus();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorText.Visibility = Visibility.Collapsed;

    /// <summary>登录页展示用的操作员视图</summary>
    public sealed record OperatorView(long Id, string Name, string RoleText, bool HasPassword);
}

/// <summary>操作员角色的显示名</summary>
internal static class OperatorRoleText
{
    public static string Of(string? role) => role switch
    {
        OperatorRole.Manager => "店长",
        OperatorRole.Cashier => "收银员",
        _ => role ?? string.Empty
    };
}

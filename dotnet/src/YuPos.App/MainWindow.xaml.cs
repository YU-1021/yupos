using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Input;
using YuPos.App.Services;
using YuPos.App.Views;
using YuPos.Domain.Runtime;

namespace YuPos.App;

/// <summary>
/// 应用外壳：顶栏 + 左侧导航 + 内容区 + 登录门。
///
/// <para>
/// 页面切换用最直白的做法（按需 new 一个 UserControl 放进 ContentControl），
/// 不引入 MVVM 框架：九个页面、每个页面状态都不复杂，
/// 引进框架带来的间接层反而让"这个按钮到底连到哪"更难查。
/// </para>
///
/// <para>
/// <b>登录门</b>：没登录时整个工作区被登录页遮住。开单要记经手人，
/// 没登录就能开单会让事后追责断链。
/// </para>
/// </summary>
public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly AppServices _services;
    private readonly ShortcutRouter _shortcuts = new();
    private readonly Dictionary<string, Func<UserControl>> _pageFactories = new(StringComparer.Ordinal);

    private string _currentPageKey = AppPages.DefaultPage;
    private UserControl? _currentPage;

    public MainWindow(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();
        DataContext = this;

        _pageFactories[AppPages.Order] = () => new OrderPage(_services);
        _pageFactories[AppPages.Cashier] = () => new CashierPage(_services);

        NavList.ItemsSource = AppPages.NavItems;

        LoginGate.Attach(_services);
        _services.Session.Changed += OnSessionChanged;
        LoginGate.SignedIn += OnSignedIn;

        RefreshChrome();
        ShowDefaultPage();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // ─────────────────────── 顶栏绑定 ───────────────────────

    public string ShopName => _services.Settings.App.ShopName;

    public string MachineText => $"机器号 {_services.Settings.App.MachineNo}";

    public string OperatorText => _services.Session.IsSignedIn
        ? $"操作员 {_services.Session.DisplayName}"
        : "未登录";

    public string CurrentPageTitle => AppPages.Find(_currentPageKey)?.Title ?? string.Empty;

    public bool IsSimulating => _services.IsSimulating;

    public string ModeText => IsSimulating ? "模拟模式（不会真实扣款与打印）" : "生产模式";

    public string ModeTagText => IsSimulating ? "模拟模式" : "生产模式";

    public Brush ModeDotBrush => (Brush)FindResource(IsSimulating ? "Brush.DotDev" : "Brush.DotOn");

    public Brush ModeTagBrush => (Brush)FindResource(IsSimulating ? "Brush.WarnDim" : "Brush.SuccessDim");

    public Brush ModeTagTextBrush => (Brush)FindResource(IsSimulating ? "Brush.Warn" : "Brush.Success");

    public Visibility SignOutVisibility => _services.Session.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoginVisibility => _services.Session.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ContentVisibility => _services.Session.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>页面切换（供登录后自动进入默认页、以及导航点击调用）</summary>
    public void Navigate(string pageKey)
    {
        if (AppPages.Find(pageKey) is null)
        {
            return;
        }

        _currentPageKey = pageKey;

        if (_pageFactories.TryGetValue(pageKey, out var factory))
        {
            _currentPage = factory();
        }
        else
        {
            // 尚未实现的页面给出明确占位，而不是空白 ——
            // 空白会让人以为"点坏了"，占位能说明"还没做"。
            _currentPage = new PlaceholderPage(AppPages.Find(pageKey)!.Value.Title);
        }

        PageHost.Content = _currentPage;

        // 导航高亮跟随（自检面板等被跳过时不强改选中项，避免高亮与实际不符）
        var target = AppPages.NavItems.FirstOrDefault(p => p.Key == pageKey);
        if (target.Title is not null && !Equals(NavList.SelectedItem, target))
        {
            NavList.SelectedItem = target;
        }

        RefreshChrome();
    }

    private void ShowDefaultPage() => Navigate(AppPages.DefaultPage);

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is AppPages.Page page && page.Key != _currentPageKey)
        {
            Navigate(page.Key);
        }
    }

    private void OnSessionChanged()
    {
        RefreshChrome();

        if (_services.Session.IsSignedIn && _currentPage is null)
        {
            ShowDefaultPage();
        }
    }

    private void OnSignedIn()
    {
        RefreshChrome();
        ShowDefaultPage();
        LoginGate.Reset();
    }

    private void OnSignOut(object sender, RoutedEventArgs e)
    {
        _services.Session.SignOut();
        _currentPage = null;
        PageHost.Content = null;
    }

    private void RefreshChrome()
    {
        OnPropertyChanged(nameof(ShopName));
        OnPropertyChanged(nameof(MachineText));
        OnPropertyChanged(nameof(OperatorText));
        OnPropertyChanged(nameof(CurrentPageTitle));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(ModeTagText));
        OnPropertyChanged(nameof(ModeDotBrush));
        OnPropertyChanged(nameof(ModeTagBrush));
        OnPropertyChanged(nameof(ModeTagTextBrush));
        OnPropertyChanged(nameof(SignOutVisibility));
        OnPropertyChanged(nameof(LoginVisibility));
        OnPropertyChanged(nameof(ContentVisibility));
    }

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>
    /// 挂上快捷键。
    /// </summary>
    /// <remarks>
    /// 只注册当前窗口能处理的动作；没有对应命令的动作会被 <see cref="ShortcutRouter"/>
    /// 跳过（不同页面能做的事不一样），不用为每个页面重新挂一遍。
    /// </remarks>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _shortcuts
            .Register(AppShortcuts.ActionOrder, new RelayCommand(() => Navigate(AppPages.Order)))
            .Register(AppShortcuts.ActionSettings, new RelayCommand(() => Navigate(AppPages.Settings)))
            .Register(AppShortcuts.ActionCash, new RelayCommand(() => Navigate(AppPages.Cashier)))
            .Register(AppShortcuts.ActionSearch, new RelayCommand(() => Navigate(AppPages.Orders)))
            .Attach(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _services.Session.Changed -= OnSessionChanged;
        base.OnClosed(e);
    }
}

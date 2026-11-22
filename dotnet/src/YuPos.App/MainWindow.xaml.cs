using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using YuPos.App.Diagnostics;
using YuPos.App.Input;
using YuPos.App.Navigation;
using YuPos.App.Services;
using YuPos.App.Views;
using YuPos.Domain.Runtime;

namespace YuPos.App;

/// <summary>
/// 应用外壳：顶栏 + 左侧导航 + 内容区 + 登录门。
///
/// <para>
/// 页面切换用最直白的做法（按需 new 一个 UserControl 放进 ContentControl），
/// 不引入 MVVM 框架：页面不多、状态都不复杂，
/// 引进框架的间接层反而让"这个按钮到底连到哪"更难查。
/// </para>
///
/// <para>
/// 顶栏文字直接写进具名控件，不走数据绑定 ——
/// 这些值只在"登录状态变化/切页"时更新，用绑定反而多一层
/// "改了属性忘了通知"的风险。
/// </para>
///
/// <para>
/// <b>登录门</b>：没登录时整个工作区被登录页遮住。开单要记经手人，
/// 没登录就能开单会让事后追责断链。
/// </para>
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly ShortcutRouter _shortcuts = new();
    private readonly Dictionary<string, Func<object?, UserControl>> _pageFactories = new(StringComparer.Ordinal);
    private readonly LoginPage _loginPage;

    private string _currentPageKey = AppPages.DefaultPage;
    private UserControl? _currentPage;

    /// <summary>定时与打印后台核对的计时器（见构造函数里的说明）</summary>
    private readonly DispatcherTimer _syncTimer;

    public MainWindow(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        _pageFactories[AppPages.Ordering] = p => new OrderPage(_services, p as OrderSession ?? OrderSession.Takeaway());
        _pageFactories[AppPages.Cashier] = _ => new CashierPage(_services);
        _pageFactories[AppPages.Orders] = _ => new OrdersPage(_services);
        _pageFactories[AppPages.TableAdmin] = _ => new TableAdminPage(_services);
        _pageFactories[AppPages.Menu] = _ => new MenuAdminPage(_services);
        _pageFactories[AppPages.Printers] = _ => new PrinterSettingsPage(_services);
        _pageFactories[AppPages.PrintQueue] = _ => new PrintQueuePage(_services);
        _pageFactories[AppPages.Settings] = _ => new SettingsPage(_services);
        _pageFactories[AppPages.Dashboard] = _ => new DashboardPage(_services);

        // 主页不是普通页面：它要"点桌台 → 带着桌名/订单去点单页"，
        // 所以把回调接上，而不是让它自己去做导航（页面不该知道外壳怎么切页）
        _pageFactories[AppPages.Home] = _ =>
        {
            var home = new HomePage(_services);
            home.TableChosen += session => Navigate(AppPages.Ordering, session);

            // 挂着的打包单在桌台图上看不见，点提示条直接去收款页
            home.TakeawayHintClick += () => Navigate(AppPages.Cashier);
            return home;
        };

        NavList.ItemsSource = AppPages.NavItems;

        _loginPage = new LoginPage(_services);
        _loginPage.SignedIn += OnSignedIn;
        LoginHost.Content = _loginPage;

        _services.Session.Changed += OnSessionChanged;

        // 关键步骤一出事（出单没出来、收款结果不明）红条要当场出现，
        // 不用等人去点"刷新" —— 这正是"发现了发现不了"的那一环
        _services.Alerts.Changed += OnAlertsChanged;

        // 设置保存之后顶栏要刷新（模式是唯一的安全开关，显示过期会误导人）
        _services.SettingsChanged += OnSettingsChanged;

        // **与 Windows 打印队列对表**：打印机预热慢时投递只能得出"已提交未确认"，
        // 纸过一会儿才出来。这里定时回来问一次，出来就把工单改成已打印 ——
        // 否则界面上那个"未确认/失败"会一直挂着，人会去补打一张造成重复。
        //
        // 说明：这是全项目唯一的 DispatcherTimer。它只在 UI 线程上跑探针与仓储写入，
        // 不启线程、不 async、不 Task.Run —— "SQLite 单连接只在 UI 线程"的约束没被打破。
        _syncTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _syncTimer.Tick += OnSyncTimerTick;

        Activated += OnWindowActivated;
        Closed += (_, _) => _syncTimer?.Stop();

        RefreshChrome();
        RefreshAlerts();
        ShowDefaultPage();
    }

    // ─────────────────────── 打印对表 ───────────────────────

    /// <summary>
    /// 切回程序时立刻核对一次（人回来了就该看到最新状态）。
    /// </summary>
    private void OnWindowActivated(object? sender, EventArgs e) => SyncPrintStatus();

    /// <summary>
    /// 每 3 秒核对一次；**没有待确认的工单时不开计时器**，省得空转。
    /// </summary>
    private void OnSyncTimerTick(object? sender, EventArgs e)
    {
        SyncPrintStatus();

        // 待办清零就停：核对的目的是把"未确认"消掉，不是常驻后台轮询
        if (HasPendingConfirmation())
        {
            return;
        }

        _syncTimer.Stop();
    }

    /// <summary>
    /// 问一次打印后台：已经打完的工单转成"已打印"。
    /// </summary>
    /// <remarks>
    /// 失败只记日志，绝不打断界面 —— 核对是旁路，不能因为它把收银页弄崩。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "与打印后台对表是旁路动作：查不动就下次再查，不能让界面挂掉。")]
    private void SyncPrintStatus()
    {
        try
        {
            var result = _services.Printing.SyncSpoolerStatuses();

            if (result.Promoted > 0)
            {
                RefreshAlerts();
                ReloadCurrentPage();
            }

            if (result.StillPrinting + result.Failed > 0)
            {
                _syncTimer.Start();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"与打印后台核对失败：{ex.Message}");
        }
    }

    /// <summary>还有"已提交未确认"的工单吗（决定要不要开计时器）</summary>
    private bool HasPendingConfirmation() =>
        _services.Printing.PendingReprints().Any(t => t.IsUnconfirmed);

    // ─────────────────────── 页面切换 ───────────────────────

    /// <summary>切到某个页面（可带参数，例如点单页的"开台/加菜"信息）</summary>
    public void Navigate(string pageKey, object? parameter = null)
    {
        if (AppPages.Find(pageKey) is null)
        {
            return;
        }

        _currentPageKey = pageKey;

        _currentPage = _pageFactories.TryGetValue(pageKey, out var factory)
            ? factory(parameter)
            // 尚未实现的页面给出明确占位，而不是空白 ——
            // 空白会让人以为"点坏了"，占位能说明"还没做"。
            : new PlaceholderPage(AppPages.Find(pageKey)!.Value.Title);

        PageHost.Content = _currentPage;

        // 导航高亮跟随（隐藏页不强改选中项，避免高亮与实际不符）
        var target = AppPages.NavItems.FirstOrDefault(p => p.Key == pageKey);
        if (target.Title is not null && !Equals(NavList.SelectedItem, target))
        {
            NavList.SelectedItem = target;
        }

        RefreshChrome();

        // 切页也刷一次：从自检面板补打完回来，红条要跟着变
        RefreshAlerts();
    }

    // ─────────────────────── 告警条 ───────────────────────

    /// <summary>
    /// 刷新顶栏红条。
    /// </summary>
    /// <remarks>
    /// 每次都现算（库 + 内存工单队列），不做缓存：
    /// 补打完一张、作废一张之后，红条必须能自己变短，否则就变成"永远挂着"的假警报。
    /// </remarks>
    private void RefreshAlerts()
    {
        var snapshot = _services.Alerts.Snapshot();

        AlertText.Text = snapshot.Headline;
        AlertBar.Visibility = snapshot.HasAny ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 告警中心说"变了"。
    /// </summary>
    /// <remarks>
    /// <b>必须切回界面线程</b>：收款轮询与打印投递可能在工作线程上报，
    /// 直接改控件会抛"调用线程无法访问此对象"。
    /// </remarks>
    private void OnAlertsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshAlerts);
            return;
        }

        RefreshAlerts();
    }

    /// <summary>设置保存后刷新顶栏（模式/店名/输出目录都可能变了）</summary>
    private void OnSettingsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                RefreshChrome();
                RefreshAlerts();
            });
            return;
        }

        RefreshChrome();
        RefreshAlerts();
    }

    /// <summary>点红条 → 去自检面板看详情</summary>
    private void OnAlertClick(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        Navigate(AppPages.Dashboard);

    private void ShowDefaultPage() => Navigate(AppPages.DefaultPage);

    /// <summary>
    /// 重载当前页面（异常自愈用）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 页面渲染或事件处理中出的错，最常见的原因是"这一页的某个状态坏了"。
    /// 整页重建比修修补补可靠：新页面按数据库里的真实数据重新加载一遍。
    /// </para>
    /// <para>
    /// <b>重载会丢掉用户正在做但还没落库的东西</b>（比如点了一半的购物车）。
    /// 所以只在出错时用，不作为常规操作。
    /// </para>
    /// </remarks>
    /// <returns>是否真的重载了（没有页面可用时返回 false）</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "自愈动作：重载失败时必须返回 false 并记日志，不能再抛出去" +
                        "（那正是「处理异常时又抛异常」的死循环）。")]
    public bool ReloadCurrentPage()
    {
        try
        {
            Navigate(_currentPageKey);
            return true;
        }
        catch (Exception ex)
        {
            Diagnostics.AppLog.Error(ex, "重载当前页面");
            return false;
        }
    }

    private void OnNavChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is AppPages.Page page && page.Key != _currentPageKey)
        {
            Navigate(page.Key);
        }
    }

    // ─────────────────────── 登录状态 ───────────────────────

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
        // **不要在这里调 _loginPage.Reset()**：免口令时 Reset 会自动再登一次，
        // 于是"进 → 重置 → 又自动进"，直接栈溢出（用户报的崩溃就是这个）。
        // 登录门的样子由登出时统一准备。
        RefreshChrome();
        ShowDefaultPage();
    }

    private void OnSignOut(object sender, RoutedEventArgs e)
    {
        // 免口令时"登出"没有意义（Reset 会立刻自动再登进同一个人），
        // 这时按钮的语义是"换一个人来收银"
        if (!_services.Session.HasPassword)
        {
            SwitchOperator();
            return;
        }

        _services.Session.SignOut();
        _currentPage = null;
        PageHost.Content = null;

        // 顺手把口令框清干净，下一个人不用先删掉上一个人输了一半的内容
        _loginPage.Reset();
        RefreshChrome();
    }

    /// <summary>
    /// 免口令时切换操作员。
    /// </summary>
    /// <remarks>
    /// <b>为什么必须有</b>：隐含操作员恒取"第一个启用的人"，两个店员轮班时
    /// 单据经手人全是同一个人 —— 退菜、作废、抹零这些操作事后查不出是谁做的，
    /// 而这套系统所有留痕都靠它。
    /// </remarks>
    private void SwitchOperator()
    {
        var options = _services.Config.Operators
            .Where(o => o.IsEnabled)
            .Select(o => (o.Id, o.Name))
            .ToList();

        if (options.Count <= 1)
        {
            System.Windows.MessageBox.Show(
                "现在只有一个启用的操作员，没有可切换的人。\n\n"
                + "要加人请在 app-config.json 的 operators 段里添加（或先启用已有的人）。",
                "切换操作员",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new ChoiceDialog("切换操作员", "这一班是谁在收银？", options) { Owner = this };

        if (dialog.ShowDialog() != true || dialog.SelectedId is not { } id)
        {
            return;
        }

        try
        {
            _services.Session.SignInAs(id);
            RefreshChrome();
        }
        catch (Domain.DomainValidationException ex)
        {
            System.Windows.MessageBox.Show(
                ex.Message,
                "切换操作员",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    // ─────────────────────── 顶栏 ───────────────────────

    private void RefreshChrome()
    {
        var signedIn = _services.Session.IsSignedIn;
        var simulating = _services.IsSimulating;

        ShopNameText.Text = _services.Settings.App.ShopName;
        PageTitleText.Text = AppPages.Find(_currentPageKey)?.Title ?? string.Empty;
        MachineText.Text = $"机器号 {_services.Settings.App.MachineNo}";
        OperatorText.Text = signedIn ? $"操作员 {_services.Session.DisplayName}" : "未登录";

        // 模式用文字 + 颜色，不用自定义徽标控件（保持原生）
        ModeText.Text = simulating ? "模拟模式（不会真实扣款与打印）" : "生产模式";
        ModeText.Foreground = (System.Windows.Media.Brush)FindResource(simulating ? "Danger" : "Ok");

        // 「切换操作员」在免口令时也有用：那是有多个店员轮班时区分经手人的唯一入口。
        // （设了口令时它是登出；免口令时它是换人 —— 见 OnSignOut。）
        SignOutButton.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;

        LoginGate.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        PageHost.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    // ─────────────────────── 快捷键 ───────────────────────

    /// <summary>
    /// 挂上快捷键。
    /// </summary>
    /// <remarks>
    /// 只注册当前窗口能处理的动作；没有对应命令的动作会被 <see cref="ShortcutRouter"/>
    /// 跳过（不同页面能做的事不一样），不必为每个页面重新挂一遍。
    /// </remarks>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _shortcuts
            .Register(AppShortcuts.ActionOrder, new RelayCommand(() => Navigate(AppPages.Home)))
            .Register(AppShortcuts.ActionSettings, new RelayCommand(() => Navigate(AppPages.Settings)))
            .Register(AppShortcuts.ActionCash, new RelayCommand(() => Navigate(AppPages.Cashier)))
            .Register(AppShortcuts.ActionSearch, new RelayCommand(() => Navigate(AppPages.Orders)))
            .Attach(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _services.Session.Changed -= OnSessionChanged;
        _services.Alerts.Changed -= OnAlertsChanged;
        _services.SettingsChanged -= OnSettingsChanged;
        _loginPage.SignedIn -= OnSignedIn;
        base.OnClosed(e);
    }
}

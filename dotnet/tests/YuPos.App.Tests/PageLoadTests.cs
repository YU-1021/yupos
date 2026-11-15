using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using YuPos.App.Services;
using YuPos.App.Views;
using YuPos.Data.Repositories;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.App.Tests;

/// <summary>
/// 「每页可达」检查：把每个页面真的 new 出来。
///
/// <para>
/// <b>为什么必须用真正的 WPF 运行时来验</b>：界面 XAML 的类型错误
/// 编译能过、普通单元测试也过，但加载时会抛 —— 用户看到的是"切到那页就闪退"。
/// 本项目真实踩过两次：
/// </para>
/// <list type="number">
///   <item><c>Style.BasedOn</c> 指向不相关的 TargetType → <b>启动</b>即崩；</item>
///   <item><c>Thickness</c> 令牌用在 <c>Width</c> 上 → 切到<b>那一页</b>即崩。</item>
/// </list>
///
/// <para>
/// 两次都不是静态检查能完全覆盖的（静态检查能挡住已知模式，
/// 但挡不住"某个属性类型不对"的所有情况）。真正加载一遍是最可靠的验收。
/// </para>
///
/// <para>
/// 全部跑在 **STA 线程**上：WPF 控件必须在 STA 里创建，否则连
/// <c>InitializeComponent</c> 都过不去。
/// </para>
/// </summary>
public class PageLoadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-pages-{Guid.NewGuid():N}");
    private readonly string _dbFile;

    public PageLoadTests()
    {
        Directory.CreateDirectory(_dir);
        _dbFile = Path.Combine(_dir, "pages.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 在共享的 WPF 测试宿主上执行（STA + 单一 Application）。
    /// 见 <see cref="WpfTestHost"/> 里对这两条 WPF 硬性约束的说明。
    /// </summary>
    internal static void RunSta(Action action) => WpfTestHost.Run(action);

    /// <summary>资源由 <see cref="WpfTestHost"/> 在启动 UI 线程时合并好，这里无需再做</summary>
    internal static void EnsureApplicationResources()
    {
        // 故意留空：宿主已经装好 Application 与 AppTheme。
        // 保留这个方法名是为了让调用点的意图清晰（"确保资源就绪"）。
    }
    /// <summary>建一个带基础数据的临时库并装配服务</summary>
    internal AppServices CreateServicesForTest() => CreateServices();

    private AppServices CreateServices()
    {
        using (var connection = SqliteDatabaseFactory.OpenReadWrite(_dbFile))
        {
            DatabaseMigrator.Migrate(connection);
            var repos = new Repositories(connection);

            var categoryId = repos.Categories.Insert(new Category
            {
                Name = "热菜",
                SortNo = 1,
                IsEnabled = true,
                CreatedAt = "2026-10-31 12:00:00"
            });

            repos.Dishes.Insert(new Dish
            {
                CategoryId = categoryId,
                Name = "小炒肉",
                PriceCent = 2800,
                IsEnabled = true,
                PrintKitchen = true,
                CreatedAt = "2026-10-31 12:00:00"
            });

            repos.Operators.Insert(new Operator
            {
                Name = "收银员",
                Role = OperatorRole.Cashier,
                IsEnabled = true,
                CreatedAt = "2026-10-31 12:00:00"
            });

            repos.Printers.Insert(new Printer
            {
                Name = "厨房打印机",
                Usage = PrinterUsage.Kitchen,
                PaperCols = 32,
                IsDefault = true,
                IsEnabled = true,
                CreatedAt = "2026-10-31 12:00:00"
            });
        }

        SqliteConnection.ClearAllPools();
        // 配置目录也隔离到临时目录：菜单是文件（menu.json），
        // 不给目录就会写到测试程序的输出目录里，并行跑时互相踩
        return AppServices.Create(_dbFile, configDirectory: _dir);
    }

    /// <summary>
    /// **每个页面都要能构造出来** —— 这正是"用户点了就闪退"的防线。
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "这里要收集**所有**页面加载失败的类型与信息，一次报全；" +
                        "只捕获特定异常会漏掉未知的 XAML 失败，测试就失去意义了。")]
    [Fact]
    public void 每个页面都必须能加载()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            using var services = CreateServices();

            // 页面工厂与 MainWindow 里注册的一致。
            // **每加一个真实页面就要加进这里** —— 这是"用户点过去不会闪退"的唯一保障。
            var factories = new (string Key, Func<AppServices, UserControl> Create)[]
            {
                (AppPages.Home, s => new YuPos.App.Views.HomePage(s)),
                (AppPages.Ordering, s => new OrderPage(s, Navigation.OrderSession.Takeaway())),
                (AppPages.Cashier, s => new CashierPage(s)),
                (AppPages.TableAdmin, s => new YuPos.App.Views.TableAdminPage(s)),
                (AppPages.Dashboard, s => new YuPos.App.Views.DashboardPage(s)),
                (AppPages.Orders, s => new YuPos.App.Views.OrdersPage(s)),
                (AppPages.Menu, s => new YuPos.App.Views.MenuAdminPage(s)),
                (AppPages.Printers, s => new YuPos.App.Views.PrinterSettingsPage(s)),
            (AppPages.PrintQueue, s => new YuPos.App.Views.PrintQueuePage(s)),
                (AppPages.Settings, s => new YuPos.App.Views.SettingsPage(s))
            };

            var failures = new List<string>();

            foreach (var (key, create) in factories)
            {
                try
                {
                    var page = create(services);
                    Assert.NotNull(page);

                    // 走一遍布局：类型不匹配之类的问题有时在测量阶段才炸
                    page.Measure(new Size(1360, 860));
                    page.Arrange(new Rect(0, 0, 1360, 860));
                    page.UpdateLayout();
                }
                catch (Exception ex)
                {
                    failures.Add($"{key}：{ex.GetType().Name} - {ex.Message}");
                }
            }

            Assert.True(
                failures.Count == 0,
                $"以下页面加载失败（用户切过去就会闪退）：\n  {string.Join("\n  ", failures)}");
        });
    }

    /// <summary>登录门也要能加载（它在启动时就出现在窗口里）。</summary>
    [Fact]
    public void 登录门必须能加载()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            using var services = CreateServices();

            var page = new LoginPage();
            page.Attach(services);
            page.Measure(new Size(400, 500));
            page.Arrange(new Rect(0, 0, 400, 500));

            Assert.NotNull(page);
        });
    }

    /// <summary>
    /// 主窗口要能构造 —— 它把顶栏、导航、登录门串在一起，
    /// 是"双击 exe 没反应"最直接的那一层。
    /// </summary>
    [Fact]
    public void 主窗口必须能构造()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            using var services = CreateServices();

            var window = new MainWindow(services);
            window.Measure(new Size(1360, 860));

            Assert.NotNull(window);
            // 不 Show()：测试环境里弹真窗口会干扰，构造 + 测量已覆盖 XAML 解析
            window.Close();
        });
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace YuPos.App.Tests;

/// <summary>
/// 布局体检：页面在多种窗口尺寸下都要撑得开、不塌。
///
/// <para>
/// <b>为什么需要它</b>：界面"错位 / 适配不好"这类问题，编译器与普通单测都发现不了，
/// 而人眼要在每个分辨率下逐个看也很费劲。这里把可以机器判定的部分固化下来：
/// </para>
/// <list type="number">
///   <item><b>不塌</b>：关键容器在最小窗口下也必须占到面积
///     （为 0 通常意味着布局比例写错、被挤没了）；</item>
///   <item><b>不越界</b>：内容不得超出窗口可视区域
///     （超出就是"被切掉"，用户看不到或点不到）；</item>
///   <item><b>不崩</b>：各种尺寸下测量与排布都不抛异常。</item>
/// </list>
///
/// <para>
/// 它替代不了人眼看观感，但能挡住"某个分辨率下按钮跑到屏幕外"这种硬问题。
/// </para>
/// </summary>
public class LayoutHealthTests : IDisposable
{
    private readonly PageLoadTests _pages = new();

    public void Dispose()
    {
        _pages.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>要体检的窗口尺寸：最小允许尺寸、常见 1366×768、全高清</summary>
    private static readonly (string Name, double Width, double Height)[] Sizes =
    [
        ("最小 900×600", 900, 600),
        ("常见 1366×768", 1366, 768),
        ("全高清 1920×1080", 1920, 1080)
    ];

    /// <summary>在指定尺寸下测量与排布，返回布局后的页面</summary>
    private static T Layout<T>(T element, double width, double height)
        where T : FrameworkElement
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        return element;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "这里要一次收集**所有**页面在所有尺寸下的排布失败，" +
                        "只捕获特定异常会漏掉未知的布局错误，测试就失去意义。")]
    [Fact]
    public void 每个页面在多种尺寸下都能排布且不抛异常()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            var pages = new (string Key, Func<UserControl> Create)[]
            {
                ("点单", () => new YuPos.App.Views.OrderPage(services, Navigation.OrderSession.Takeaway())),
                ("收银", () => new YuPos.App.Views.CashierPage(services)),
                ("订单管理", () => new YuPos.App.Views.OrdersPage(services)),
                ("占位页", () => new YuPos.App.Views.PlaceholderPage("订单详情"))
            };

            var failures = new List<string>();

            foreach (var (key, create) in pages)
            {
                foreach (var (sizeName, w, h) in Sizes)
                {
                    try
                    {
                        Layout(create(), w, h);
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{key} @ {sizeName}：{ex.GetType().Name} - {ex.Message}");
                    }
                }
            }

            Assert.True(failures.Count == 0, $"以下页面排布失败：\n  {string.Join("\n  ", failures)}");
        });
    }

    /// <summary>
    /// 关键容器在**最小窗口**下也必须有面积。
    /// </summary>
    /// <remarks>
    /// 用最小尺寸而不是大尺寸：小尺寸才暴露"被挤没"的问题，
    /// 而大尺寸下什么都显得正常。
    /// </remarks>
    [Fact]
    public void 点单页关键区域在最小窗口下不塌()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            const double w = 900;
            const double h = 600;
            var page = Layout(new YuPos.App.Views.OrderPage(services, Navigation.OrderSession.Takeaway()), w, h);

            AssertArea(page, "MenuBrowser", w, h);
            AssertArea(page, "CartPanel", w, h);
            AssertArea(page, "CategoryList", w, h);
            AssertArea(page, "TotalText", w, h);
            // 顶部只显示"这是哪一桌"，不再有选桌区（桌台在主页选好了）
            AssertArea(page, "SessionText", w, h);
        });
    }
    [Fact]
    public void 收银页关键区域在最小窗口下不塌()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            const double w = 900;
            const double h = 600;
            var page = Layout(new YuPos.App.Views.CashierPage(services), w, h);

            // 左栏从"挂单列表"换成了桌台图（与点菜主页同一套控件）
            AssertArea(page, "MapHost", w, h);
            AssertArea(page, "CartPanel", w, h);
            AssertArea(page, "ScanInput", w, h);
            AssertArea(page, "TotalText", w, h);
        });
    }

    /// <summary>
    /// 元素必须有面积，且不能跑到窗口外面去。
    /// </summary>
    private static void AssertArea(FrameworkElement root, string name, double windowWidth, double windowHeight)
    {
        var element = root.FindName(name) as FrameworkElement
            ?? throw new InvalidOperationException($"页面上找不到名为 {name} 的元素");

        Assert.True(
            element.ActualWidth > 1 && element.ActualHeight > 1,
            $"{name} 在 {windowWidth}×{windowHeight} 下没有面积" +
            $"（{element.ActualWidth:F0}×{element.ActualHeight:F0}）—— 布局比例可能写错了");

        // 换算到根元素的坐标系，确认没有跑到可视区域外
        var transform = element.TransformToAncestor(root);
        var bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        Assert.True(
            bounds.Right <= windowWidth + 1 && bounds.Bottom <= windowHeight + 1 && bounds.Left >= -1 && bounds.Top >= -1,
            $"{name} 超出了窗口可视区域：元素 {bounds.Left:F0},{bounds.Top:F0} " +
            $"{bounds.Width:F0}×{bounds.Height:F0}，窗口 {windowWidth}×{windowHeight}");
    }

    /// <summary>
    /// 页面里不应出现"内容被父容器裁掉"的情况。
    /// </summary>
    /// <remarks>
    /// 只检查**没有滚动条**的容器：带 ScrollViewer 的地方本来就允许内容超出
    /// （那正是滚动条的用途）。这里抓的是"既超出又滚不了" —— 内容就永久看不见了。
    /// </remarks>
    [Fact]
    public void 不含滚动条的容器不得裁掉内容()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            var page = Layout(new YuPos.App.Views.OrderPage(services, Navigation.OrderSession.Takeaway()), 900, 600);
            var problems = new List<string>();

            Walk(page, problems);

            Assert.True(problems.Count == 0, $"发现被裁掉的内容：\n  {string.Join("\n  ", problems)}");
        });

        static void Walk(DependencyObject node, List<string> problems)
        {
            var count = VisualTreeHelper.GetChildrenCount(node);

            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);

                if (child is FrameworkElement { ActualHeight: > 1 } element &&
                    element.ClipToBounds &&
                    !HasScrollAncestor(element))
                {
                    // 有子元素超出自身高度、又裁切、又没有滚动祖先 → 永久看不见
                    var overflow = MeasureOverflow(element);
                    if (overflow > 1)
                    {
                        problems.Add(
                            $"{element.GetType().Name}({element.Name}) 裁掉了 {overflow:F0} 高度，" +
                            "且没有滚动条 —— 这部分内容用户永远看不到");
                    }
                }

                Walk(child, problems);
            }
        }

        static bool HasScrollAncestor(DependencyObject node)
        {
            var current = node;
            while (current is not null)
            {
                if (current is ScrollViewer)
                {
                    return true;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return false;
        }

        static double MeasureOverflow(FrameworkElement element)
        {
            var max = 0.0;
            var count = VisualTreeHelper.GetChildrenCount(element);

            for (var i = 0; i < count; i++)
            {
                if (VisualTreeHelper.GetChild(element, i) is FrameworkElement child)
                {
                    max = Math.Max(max, child.ActualHeight - element.ActualHeight);
                }
            }

            return max;
        }
    }

    /// <summary>
    /// 界面上不得出现"对象的默认字符串"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 真实踩过：分类列表的 <c>ListBox</c> 忘了给 <c>DisplayMemberPath</c> / <c>ItemTemplate</c>，
    /// 而数据项是个 <c>record</c> —— 屏幕上就直接显示
    /// 「CategoryView { Id = 1, Name = 热菜 }」。
    /// </para>
    /// <para>
    /// 这类问题编译、单测、页面加载全都发现不了（页面没崩，只是内容难看），
    /// 只能靠"把渲染出来的文字捞出来看一眼"。所以这里遍历可视树，
    /// 把所有 <c>TextBlock</c> 的文字收集起来做模式检查。
    /// </para>
    /// </remarks>
    [Fact]
    public void 界面文字不得泄露类型名()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            SeedRenderableData(services);

            var problems = new List<string>();

            foreach (var (name, page) in new (string, FrameworkElement)[]
                     {
                         // **所有页面都要在这里** —— 漏一个就意味着那页的
                         // "列表显示成 CategoryOption{Id=1, Name=热菜}" 没人拦。
                         // 这个 bug 已经犯过三次：分类列表、出品口下拉、分类下拉。
                         // 复核时又发现「系统设置」一直没进这个名单（它有 4 个下拉框，
                         // 正是最容易出这种问题的地方），一并补上。
                         ("点菜", Layout(new YuPos.App.Views.HomePage(services), 1200, 800)),
                         ("点菜明细", Layout(new YuPos.App.Views.OrderPage(services, Navigation.OrderSession.Takeaway()), 1200, 800)),
                         ("收银", Layout(new YuPos.App.Views.CashierPage(services), 1200, 800)),
                         ("订单管理", Layout(new YuPos.App.Views.OrdersPage(services), 1200, 800)),
                         ("桌台管理", Layout(new YuPos.App.Views.TableAdminPage(services), 1200, 800)),
                         ("菜单管理", Layout(new YuPos.App.Views.MenuAdminPage(services), 1200, 800)),
                         ("打印机设置", Layout(new YuPos.App.Views.PrinterSettingsPage(services), 1200, 800)),
                ("打印队列", Layout(new YuPos.App.Views.PrintQueuePage(services), 1200, 800)),
                         ("系统设置", Layout(new YuPos.App.Views.SettingsPage(services), 1200, 800)),
                         ("自检面板", Layout(new YuPos.App.Views.DashboardPage(services), 1200, 800)),
                         ("登录", Layout(new YuPos.App.Views.LoginPage(services), 600, 500))
                     })
            {
                foreach (var text in CollectTexts(page))
                {
                    if (LooksLikeDefaultToString(text))
                    {
                        problems.Add($"{name}页：显示「{text}」");
                    }
                }
            }

            Assert.True(
                problems.Count == 0,
                "界面上出现了对象的默认 ToString（通常是列表忘了给 ItemTemplate 或 DisplayMemberPath）：\n  " +
                string.Join("\n  ", problems));
        });
    }

    /// <summary>放点数据，让列表真的有项可渲染（空列表什么都暴露不出来）</summary>
    private static void SeedRenderableData(YuPos.App.Services.AppServices services)
    {
        var repos = services.Repositories;

        var categoryId = repos.Categories.Insert(new YuPos.Domain.Entities.Category
        {
            Name = "酒水饮料",
            SortNo = 2,
            IsEnabled = true,
            CreatedAt = "2026-10-31 12:00:00"
        });

        repos.Dishes.Insert(new YuPos.Domain.Entities.Dish
        {
            CategoryId = categoryId,
            Name = "冰镇啤酒",
            PriceCent = 800,
            IsEnabled = true,
            PrintKitchen = false,
            CreatedAt = "2026-10-31 12:00:00"
        });

        // 造一张挂单，让收银页的挂单列表与明细都有内容
        var cart = new YuPos.Domain.Orders.DraftCart();
        cart.SetTable("6");
        var dish = repos.Dishes.All().First();
        cart.AddDish(dish, categoryName: "热菜");
        services.Orders.CreateOrder(cart, services.Repositories.Operators.All()[0].Id);
    }

    /// <summary>遍历可视树，收集所有可见文字</summary>
    private static List<string> CollectTexts(DependencyObject node)
    {
        var texts = new List<string>();

        if (node is TextBlock { Text.Length: > 0 } block)
        {
            texts.Add(block.Text);
        }

        // ContentPresenter 直接承载字符串时也会显示出来（没有模板的列表就走这条路）
        if (node is ContentPresenter { Content: string s } && s.Length > 0)
        {
            texts.Add(s);
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            texts.AddRange(CollectTexts(VisualTreeHelper.GetChild(node, i)));
        }

        return texts;
    }

    /// <summary>像不像 <c>类型名 { 属性 = 值 }</c> 这种默认 ToString</summary>
    private static bool LooksLikeDefaultToString(string text)
    {
        // 形如 CategoryView { Id = 1, Name = 热菜 }
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*\w+\s*\{\s*\w+\s*="))
        {
            return true;
        }

        // 形如 { Id = 1 } （匿名/缩写形式）
        return System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*\{\s*\w+\s*=.*\}\s*$");
    }
}
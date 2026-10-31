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
                ("点单", () => new YuPos.App.Views.OrderPage(services)),
                ("收银", () => new YuPos.App.Views.CashierPage(services)),
                ("占位页", () => new YuPos.App.Views.PlaceholderPage("订单管理"))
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
            var page = Layout(new YuPos.App.Views.OrderPage(services), w, h);

            AssertArea(page, "MenuBrowser", w, h);
            AssertArea(page, "CartPanel", w, h);
            AssertArea(page, "CategoryList", w, h);
            AssertArea(page, "TotalText", w, h);
            AssertArea(page, "TableItems", w, h);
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

            AssertArea(page, "PendingList", w, h);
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

            var page = Layout(new YuPos.App.Views.OrderPage(services), 900, 600);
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
}

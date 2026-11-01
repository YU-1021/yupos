using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Navigation;
using YuPos.App.Services;
using YuPos.App.Views;

namespace YuPos.App.Tests;

/// <summary>
/// 点单页的交互流程（"用户点下去会发生什么"）。
///
/// <para>
/// <b>为什么要有它</b>：真实反馈过两个问题 ——
/// </para>
/// <list type="number">
///   <item>从桌台图点进来后，点单页上方还摆着一排桌号选择，又乱又让人以为要点两遍；</item>
///   <item><b>开单后页面清空了购物车、却不显示已点的菜，看着像没成功，也没法接着加菜</b>。</item>
/// </list>
///
/// <para>
/// 这两个都不是"页面能不能加载"能发现的 —— 页面加载得好好的，是<b>点了之后的状态不对</b>。
/// 所以这里模拟真实的点击，直接断言"点完之后屏幕上是什么"。
/// </para>
/// </summary>
public class OrderingFlowTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 登录一个操作员。
    /// </summary>
    /// <remarks>
    /// 这是必须的一步：开单要记经手人，没登录时 <c>RequireOperatorId</c> 会拒绝 ——
    /// 漏掉它测试会表现为"点了开单没反应"（其实是弹了错误提示）。
    /// </remarks>
    private static void SignIn(AppServices services) =>
        services.Session.SignIn(services.Repositories.Operators.All()[0].Id);
    /// <summary>按名字找具名控件</summary>
    private static T Find<T>(FrameworkElement root, string name)
        where T : FrameworkElement =>
        root.FindName(name) as T
        ?? throw new InvalidOperationException($"页面上找不到名为 {name} 的控件");

    /// <summary>在可视树里找第一个菜品按钮（ItemsControl 生成的，没有名字）</summary>
    private static Button? FindDishButton(DependencyObject node)
    {
        if (node is Button { Tag: OrderPage.DishView })
        {
            return (Button)node;
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var found = FindDishButton(VisualTreeHelper.GetChild(node, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>
    /// 开台 → 点一道菜 → 开单 → **页面必须留在原地并切到加菜模式**。
    /// </summary>
    /// <remarks>
    /// 这是用户报的那个问题：开完单如果页面还是空购物车、也不列已点的菜，
    /// 收银员会以为没开成，更不知道要去哪儿加菜。
    /// </remarks>
    [Fact]
    public void 开单后页面应留在原地并切到加菜模式()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var page = new OrderPage(services, OrderSession.NewTable("6", 3));
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var saveButton = Find<Button>(page, "SaveButton");
            var existingArea = Find<GroupBox>(page, "ExistingArea");

            // 还没开单：按钮是"开单"，已点菜品区不显示
            Assert.Equal("开单", saveButton.Content as string);
            Assert.Equal(Visibility.Collapsed, existingArea.Visibility);

            // 点一道菜
            var dishButton = FindDishButton(page);
            Assert.NotNull(dishButton);
            Click(dishButton);

            // 开单
            Click(saveButton);

            // 关键断言：留在本页、按钮变"加菜"、已点菜品列出来
            Assert.Equal("加菜", saveButton.Content as string);
            Assert.Equal(Visibility.Visible, existingArea.Visibility);

            var title = Find<TextBlock>(page, "SessionText");
            Assert.Contains("6 号桌", title.Text, StringComparison.Ordinal);
            // 开完单要显示单号，让人确认确实开成了
            Assert.Contains("-", title.Text, StringComparison.Ordinal);
        });
    }

    /// <summary>开单后接着点菜应当"加菜"到同一张单，而不是又开一张新单。</summary>
    [Fact]
    public void 开单后再点菜应追加到同一张单()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var page = new OrderPage(services, OrderSession.NewTable("7", 2));
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var saveButton = Find<Button>(page, "SaveButton");

            Click(FindDishButton(page)!);
            Click(saveButton);   // 开单

            Assert.Single(services.Repositories.Orders.All());

            Click(FindDishButton(page)!);
            Click(saveButton);   // 加菜

            // 仍然只有一张单，但明细变成了两条
            Assert.Single(services.Repositories.Orders.All());

            var orderId = services.Repositories.Orders.All()[0].Id;
            var detail = services.Orders.GetDetail(orderId)!;
            Assert.Equal(2, detail.Lines.Effective.Count(l => l.EffectiveQty > 0));
        });
    }

    /// <summary>
    /// 加菜模式进来（从主页点有客的桌）时，已点菜品应当**立刻**显示出来。
    /// </summary>
    [Fact]
    public void 加菜模式进来就显示已点菜品()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            // 先开一张单（借助页面自己走一遍，最贴近真实路径）
            var first = new OrderPage(services, OrderSession.NewTable("8", 4));
            first.Measure(new Size(1200, 800));
            first.Arrange(new Rect(0, 0, 1200, 800));
            first.UpdateLayout();
            Click(FindDishButton(first)!);
            Click(Find<Button>(first, "SaveButton"));

            var orderId = services.Repositories.Orders.All()[0].Id;

            // 再以"加菜"身份进同一张单
            var again = new OrderPage(services, OrderSession.AddTo(orderId));
            again.Measure(new Size(1200, 800));
            again.Arrange(new Rect(0, 0, 1200, 800));
            again.UpdateLayout();

            var existingArea = Find<GroupBox>(again, "ExistingArea");
            Assert.Equal(Visibility.Visible, existingArea.Visibility);
            Assert.Equal("加菜", Find<Button>(again, "SaveButton").Content as string);

            // 出单到厨房在加菜模式下应可直接用
            Assert.True(Find<Button>(again, "SendKitchenButton").IsEnabled);
        });
    }

    /// <summary>
    /// 点单页不应再有选桌区 —— 桌台在主页的桌台图上选好了，
    /// 这里再摆一排会让人以为要点两遍。
    /// </summary>
    [Fact]
    public void 点单页不应再有选桌区()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var page = new OrderPage(services, OrderSession.NewTable("6", 2));

            // 具名控件里不应再有桌号列表或打包按钮
            Assert.Null(page.FindName("TableItems"));
            Assert.Null(page.FindName("PackButton"));
            // 但要有"这是哪一桌"的说明
            Assert.NotNull(page.FindName("SessionText"));
        });
    }
}

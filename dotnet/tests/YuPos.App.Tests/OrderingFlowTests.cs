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
        services.Session.SignIn();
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

    /// <summary>
    /// **加菜之后必须还能打出加菜单**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是真实发生过的缺陷：出完首菜单后，出单按钮会变成"厨房单已出齐"并禁用；
    /// 加菜时只刷了购物车与已点菜品，<b>忘了刷这个按钮</b>，
    /// 于是按钮一直禁用 —— 表现就是"加了菜却打不出加菜单"。
    /// </para>
    /// <para>
    /// 服务层（<c>SendKitchen</c>）当时是好的，所以只测服务层发现不了；
    /// 必须像这样<b>通过界面点一遍</b>：开单 → 出首菜单 → 加菜 → 再出单。
    /// </para>
    /// </remarks>
    [Fact]
    public void 加菜后出单按钮必须重新可用()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var page = new OrderPage(services, OrderSession.NewTable("9", 2));
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var saveButton = Find<Button>(page, "SaveButton");
            var kitchenButton = Find<Button>(page, "SendKitchenButton");

            // ① 点一道菜 → 开单：此时待出"首菜单"
            Click(FindDishButton(page)!);
            Click(saveButton);
            Assert.True(kitchenButton.IsEnabled);
            Assert.Contains("打首菜单", kitchenButton.Content as string, StringComparison.Ordinal);

            // ② 出首菜单：出完就没有待出的了，按钮应当禁用
            Click(kitchenButton);
            Assert.False(kitchenButton.IsEnabled);
            Assert.Equal("厨房单已出齐", kitchenButton.Content as string);

            // ③ 再加一道菜 —— **这里以前不刷按钮，于是加菜单永远打不出去**
            Click(FindDishButton(page)!);
            Click(saveButton);

            Assert.True(
                kitchenButton.IsEnabled,
                "加菜之后出单按钮必须重新可用，否则加菜单打不出去");
            Assert.Contains("打加菜单", kitchenButton.Content as string, StringComparison.Ordinal);

            // ④ 再点一次：加菜单确实出得去，出完又回到"已出齐"
            Click(kitchenButton);
            Assert.False(kitchenButton.IsEnabled);
            Assert.Equal("厨房单已出齐", kitchenButton.Content as string);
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
    /// 已点菜品列表里，多份的菜也要带圈号（用户 2026-11-01 要求）。
    /// </summary>
    /// <remarks>
    /// 加菜模式下如果只看到两行"小炒肉"，就不知道哪一份是哪一份 ——
    /// 编号必须与点菜页的购物车、厨房单一致。
    /// </remarks>
    [Fact]
    public void 已点菜品多份时也带圈号()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var dish = services.Repositories.Dishes.All()[0];
            var cart = new YuPos.Domain.Orders.DraftCart();
            cart.SetTable("8");
            cart.AddDish(dish, categoryName: "热菜");
            cart.AddDish(dish, categoryName: "热菜");
            var order = services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());

            var page = new OrderPage(services, OrderSession.AddTo(order.Id));
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var list = (ItemsControl)page.FindName("ExistingList")!;
            var texts = list.Items.Cast<object>()
                .Select(item => item.GetType().GetProperty("DishText")!.GetValue(item) as string ?? string.Empty)
                .ToArray();

            Assert.Equal(2, texts.Length);
            Assert.Contains($"{dish.Name} ①", texts);
            Assert.Contains($"{dish.Name} ②", texts);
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

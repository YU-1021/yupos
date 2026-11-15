using System.Windows;
using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.App.Views;
using YuPos.Domain.Orders;

namespace YuPos.App.Tests;

/// <summary>
/// 点单页的"挂着的打包单"提示（审计 P10.8）。
/// </summary>
/// <remarks>
/// <para>
/// 打包不占桌，所以不进桌台图（那是设计）。但它的全部入口原来只在收款页 ——
/// 服务员在点单页看完桌台就走，挂着的打包单无人提醒，容易漏做。
/// 这里靠一条可见的提示补上，而不是往桌台图里画卡片
/// （画进去会让人以为有张"看不见的桌"）。
/// </para>
/// <para>
/// 反向验证点：把 <c>HomePage.ReloadTakeawayHint</c> 的统计改成恒为 0，两条用例变红。
/// </para>
/// </remarks>
public class HomePageTakeawayHintTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>没有挂着的打包单时不显示提示条。</summary>
    [Fact]
    public void 没有打包单时不显示提示()
    {
        PageLoadTests.RunSta(() =>
        {
            using var services = _host.CreateServicesForTest();

            var page = new HomePage(services);

            Assert.Equal(Visibility.Collapsed, HintOf(page).Visibility);
        });
    }

    /// <summary>有挂着的打包单时显示提示，并说清几张。</summary>
    [Fact]
    public void 有打包单时显示提示并给出张数()
    {
        PageLoadTests.RunSta(() =>
        {
            using var services = _host.CreateServicesForTest();

            _ = CreateTakeawayOrder(services);

            var page = new HomePage(services);

            Assert.Equal(Visibility.Visible, HintOf(page).Visibility);
            Assert.Contains("1 张", HintTextOf(page).Text, StringComparison.Ordinal);
        });
    }

    private static Border HintOf(HomePage page) => (Border)page.FindName("TakeawayHint")!;

    private static TextBlock HintTextOf(HomePage page) => (TextBlock)page.FindName("TakeawayHintText")!;

    /// <summary>开一张打包单（桌名为空 = 打包带走）</summary>
    private static long CreateTakeawayOrder(AppServices services)
    {
        services.Session.SignIn();

        var dish = services.MenuAdmin.AllDishes()[0];

        var cart = new DraftCart();
        cart.SetTable(null);
        cart.AddDish(dish);

        return services.Orders.CreateOrder(cart, services.Session.RequireOperatorId()).Id;
    }
}

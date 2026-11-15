using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.App.Views;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.App.Tests;

/// <summary>
/// 收银页「实收金额」框的换单行为（审计 S1）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是唯一"按几下鼠标就静默少钱"的路径</b>：A 单应收 100，收银员在实收框里输 80
/// （想给优惠），顾客临时改主意或点错桌，直接点 B 单（应收 200）——
/// 框里仍是 80，确认框还会把它说成"优惠 120 元"，收款、流水、对账全都"合法"。
/// </para>
/// <para>
/// 反向验证点：把 <c>Select()</c> 里的 <c>PaidBox.Clear()</c> 删掉，本组两条全红。
/// </para>
/// </remarks>
public class CashierPaidBoxTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 换到另一张单时实收框必须清空()
    {
        PageLoadTests.RunSta(() =>
        {
            // **服务必须在同一个 STA 线程里创建**：整个程序共用一条 SQLite 连接，
            // 仓储会断言"跨线程使用"（那正是我们要的守卫）
            using var services = _host.CreateServicesForTest();

            var first = CreateOrder(services, "1");
            var second = CreateOrder(services, "2");

            var page = new CashierPage(services);
            var paid = PaidBoxOf(page);
            var hint = HintOf(page);

            page.Select(first.Id);
            paid.Text = "8";

            // 换单
            page.Select(second.Id);

            Assert.Equal(string.Empty, paid.Text);

            // 差额提示也要回到"留空 = 全额"，不能留着上一张单的"优惠 ￥xx"
            Assert.Contains("留空", hint.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void 还没选单就输入的数字不会被带到选中单上()
    {
        PageLoadTests.RunSta(() =>
        {
            using var services = _host.CreateServicesForTest();

            var order = CreateOrder(services, "3");

            var page = new CashierPage(services);
            var paid = PaidBoxOf(page);

            // 先输数字，再选单（提示是空的，但收款会按这个数收 —— 原来就是这样）
            paid.Text = "5";

            page.Select(order.Id);

            Assert.Equal(string.Empty, paid.Text);
        });
    }

    private static TextBox PaidBoxOf(CashierPage page) =>
        (TextBox)page.FindName("PaidBox");

    private static TextBlock HintOf(CashierPage page) =>
        (TextBlock)page.FindName("DiscountText");

    private static Order CreateOrder(AppServices services, string table)
    {
        services.Session.SignIn();

        var dish = services.MenuAdmin.AllDishes()[0];

        var cart = new DraftCart();
        cart.SetTable(table);
        cart.AddDish(dish);

        return services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());
    }
}

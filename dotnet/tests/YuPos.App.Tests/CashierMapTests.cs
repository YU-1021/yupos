using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.Domain;
using YuPos.App.Views;
using YuPos.Domain.Orders;

namespace YuPos.App.Tests;

/// <summary>
/// 收银页：左栏桌台图 + 退菜数量。
///
/// <para>
/// 收银页左栏从"挂单列表"改成了<b>桌台图</b>（与点菜主页同一个控件）：
/// 收银员找单的方式与店里一致 —— 客人在哪一桌就点哪一桌，
/// 不用在一串单号里认。
/// </para>
/// </summary>
public class CashierMapTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void SignIn(YuPos.App.Services.AppServices services) =>
        services.Session.SignIn(services.Repositories.Operators.All()[0].Id);

    /// <summary>在可视树里找第一个桌位按钮</summary>
    private static Button? FindTableButton(DependencyObject node, string tableName)
    {
        if (node is Button { Tag: TableMapView.SlotView slot } button &&
            string.Equals(slot.TableName, tableName, StringComparison.Ordinal))
        {
            return button;
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var found = FindTableButton(VisualTreeHelper.GetChild(node, i), tableName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>点有未结账单的桌台 → 直接选中那一桌的单进入收款</summary>
    [Fact]
    public void 点有客的桌台应选中该桌的单()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            // 测试库已按初始数据种好桌台（大厅 1~12），直接用 6 号桌
            var cart = new DraftCart();
            cart.SetTable("6");
            cart.SetPeopleCount(3);
            cart.AddDish(services.Repositories.Dishes.All()[0], qty: 2, categoryName: "热菜");
            var order = services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());

            var page = new CashierPage(services);
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            // 点之前：右侧是初始态（合计归零，不能还留着别人的数字）
            var total = (TextBlock)page.FindName("TotalText")!;
            Assert.Equal(Money.ToYuanWithSymbol(0), total.Text);

            var button = FindTableButton(page, "6");
            Assert.NotNull(button);
            Click(button);

            // 点之后：这张单被选中，合计与明细都出来了
            Assert.Equal(Money.ToYuanWithSymbol(order.TotalCent), total.Text);

            var lines = (ItemsControl)page.FindName("LineList")!;
            Assert.NotEmpty(lines.Items);
        });
    }

    /// <summary>点空闲桌台不选任何单，并给出说明（不能静默无反应）</summary>
    [Fact]
    public void 点空闲桌台不选单但要有提示()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            // 测试库已种好桌台；9 号桌不开单，用来验证"点空闲桌"
            var page = new CashierPage(services);
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var button = FindTableButton(page, "9");
            Assert.NotNull(button);
            Click(button);

            var total = (TextBlock)page.FindName("TotalText")!;
            Assert.Equal(Money.ToYuanWithSymbol(0), total.Text);

            var message = (TextBlock)page.FindName("MessageText")!;
            Assert.Equal(Visibility.Visible, message.Visibility);
            Assert.Contains("没有未结账单", message.Text, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// 退菜数量下拉：范围是 1..这一行的份数，默认 1。
    /// </summary>
    /// <remarks>
    /// 用户报过"多份的无法选择数量"——原来固定退 1 份，
    /// 点了 5 份要退 3 份得连点三次，又慢又容易多点。
    /// </remarks>
    [Fact]
    public void 退菜数量下拉覆盖全部份数()
    {
        var row = new CashierPage.LineRow(
            id: 1,
            dishName: "小炒肉",
            qty: 5,
            priceCent: 2800,
            unitText: "份",
            amountText: "140.00",
            remark: null,
            tagText: string.Empty);

        Assert.Equal([1L, 2L, 3L, 4L, 5L], row.VoidOptions);
        Assert.Equal(1L, row.VoidQty);

        // 只有 1 份时下拉也只有 1 项（不会出现"退 0 份"或超出份数的选项）
        var single = new CashierPage.LineRow(2, "米饭", 1, 300, "份", "3.00", null, string.Empty);
        Assert.Equal([1L], single.VoidOptions);
    }
}

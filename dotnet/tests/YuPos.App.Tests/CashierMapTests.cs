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
        services.Session.SignIn();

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
            cart.AddDish(services.MenuAdmin.AllDishes()[0], qty: 2, categoryName: "热菜");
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
    /// <summary>
    /// 收银页明细**按行列出，行上带数量**，并且退菜数量下拉覆盖 1..这一行的数量。
    /// </summary>
    /// <remarks>
    /// 用户 2026-11-01 定稿：点菜是按行合并数量的，所以退菜要能选"退几份"——
    /// 点了 5 份要退 3 份时，连点三次既慢又容易多点。
    /// </remarks>
    [Fact]
    public void 收银页明细带数量且退菜可选退几份()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var hot = services.MenuAdmin.AllDishes()[0];

            var cart = new DraftCart();
            cart.SetTable("6");
            cart.AddDish(hot, categoryName: "热菜", qty: 3);

            // 同一样菜只有一行：再点一次是数量加一，备注写在这一行上
            var line = cart.AddDish(hot, categoryName: "热菜");
            cart.SetLineRemark(line.LineId, "一份少辣一份免葱");

            var order = services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());

            var page = new CashierPage(services);
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var select = page.GetType().GetMethod(
                "Select",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!;
            select.Invoke(page, [order.Id]);
            page.UpdateLayout();

            var lines = (ItemsControl)page.FindName("LineList")!;
            var rows = lines.Items.Cast<object>().ToArray();

            // 同一样菜只有一行（数量 4），备注一条
            var row = Assert.Single(rows);

            Assert.Equal(hot.Name, row.GetType().GetProperty("DishName")!.GetValue(row) as string);
            Assert.Equal(4L, (long)row.GetType().GetProperty("Qty")!.GetValue(row)!);
            Assert.Equal("一份少辣一份免葱", row.GetType().GetProperty("Remark")!.GetValue(row) as string);

            // 退菜数量下拉覆盖 1..这一行的数量
            var options = ((System.Collections.IEnumerable)row.GetType().GetProperty("VoidOptions")!.GetValue(row)!)
                .Cast<long>().ToArray();

            Assert.Equal([1L, 2L, 3L, 4L], options);
        });
    }

    /// <summary>
    /// 退其中一份只影响那一份。
    /// </summary>
    [Fact]
    public void 退其中一份只影响那一份()
    {
        using var services = _host.CreateServicesForTest();
        SignIn(services);

        var dish = services.MenuAdmin.AllDishes()[0];
        var cart = new DraftCart();
        cart.SetTable("6");
        var line = cart.AddDish(dish, categoryName: "热菜", qty: 3);
        var order = services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());

        // 一行 3 份
        var rows = services.Orders.GetDetail(order.Id)!.Lines.Normal;
        Assert.Equal(3, Assert.Single(rows).EffectiveQty);
        Assert.Equal(dish.PriceCent * 3, order.TotalCent);

        // 退 2 份 → 只剩 1 份的钱
        var after = services.Orders.VoidItem(
            order.Id,
            line.LineId,
            qty: 2,
            services.Session.RequireOperatorId());

        Assert.Equal(dish.PriceCent, after.TotalCent);

        var effective = services.Orders.GetDetail(order.Id)!.Lines.Effective
            .Where(l => l.EffectiveQty > 0).ToArray();

        Assert.Equal(1, Assert.Single(effective).EffectiveQty);
    }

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
    /// 开台时选「不限」（人数 0）的桌台，桌台图上只显示开台时间，不写"0人"。
    /// </summary>
    /// <remarks>
    /// 0 是领域里既有的"未填"值（打包单、导航直接进来也是 0）。
    /// 如果照原样拼成"0人 19:30"，收银员会以为这桌没人却挂着单。
    /// </remarks>
    [Fact]
    public void 人数不限的桌台只显示开台时间()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SignIn(services);

            var cart = new DraftCart();
            cart.SetTable("7");
            cart.SetPeopleCount(0);
            cart.AddDish(services.MenuAdmin.AllDishes()[0], categoryName: "热菜");
            services.Orders.CreateOrder(cart, services.Session.RequireOperatorId());

            var page = new CashierPage(services);
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            page.UpdateLayout();

            var button = FindTableButton(page, "7");
            Assert.NotNull(button);

            var slot = (TableMapView.SlotView)button!.Tag;

            Assert.DoesNotContain("0人", slot.Hint, StringComparison.Ordinal);
            Assert.Matches(@"^\d{2}:\d{2}$", slot.Hint);
        });
    }
}
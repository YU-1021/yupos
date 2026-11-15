using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 菜单外置之后的行为：改价不影响历史单据，菜单文件里手写的菜也能下单。
/// </summary>
/// <remarks>
/// <para><b>为什么这两条值得单独守</b>：</para>
/// <list type="number">
///   <item><b>改价不能改历史</b>。店主把 28 改成 30 之后，昨天那张单还必须是 28 ——
///     否则月底对账、顾客拿单回来核对，全都说不清。</item>
///   <item><b>文件里加的菜要能卖</b>。以前 <c>order_item.dish_id</c> 有指向
///     <c>dish</c> 表的外键，只在 <c>menu.json</c> 里存在的菜一点就报
///     <c>FOREIGN KEY constraint failed</c>。这条用例就是那个坑的守门员。</item>
/// </list>
/// </remarks>
public class MenuExternalizationTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public MenuExternalizationTests() => _db.CreateService();

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 改价之后历史订单还是当时的价格()
    {
        var menu = _db.CreateMenuService();
        var category = menu.Categories(includeDisabled: true).First(c => c.Name == "热菜");
        var dish = menu.DishesIn(category.Id).First(d => d.Name == "小炒肉");

        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(dish, qty: 1, categoryName: category.Name);
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        // 第二天涨价
        menu.UpdateDish(dish.Id, dish.Name, 3000, dish.Unit, dish.PrintKitchen);

        var item = _db.Repositories.OrderItems.ListByOrder(order.Id).Single();
        Assert.Equal(2800, item.PriceCent);
        Assert.Equal(2800, _db.Repositories.Orders.GetByKey(order.Id)!.TotalCent);

        // 点菜页看到的是新价（菜品 id 不变，历史引用继续有效）
        Assert.Equal(3000, menu.DishesIn(category.Id).Single(d => d.Id == dish.Id).PriceCent);
    }

    [Fact]
    public void 只在菜单文件里的菜也能下单()
    {
        var menu = _db.CreateMenuService();
        var category = menu.Categories(includeDisabled: true).First();

        var dish = menu.AddDish(category.Id, "菜单文件里手写的菜", 1500);

        // 关键前提：库里**没有**这道菜（它只存在于 menu.json）
        Assert.Null(_db.Repositories.Dishes.GetByKey(dish.Id));

        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(dish, qty: 2, categoryName: category.Name);

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        Assert.Equal(3000, order.TotalCent);

        var item = _db.Repositories.OrderItems.ListByOrder(order.Id).Single();
        Assert.Equal(dish.Id, item.DishId);
        Assert.Equal("菜单文件里手写的菜", item.DishName);
    }

    [Fact]
    public void 停用分类后点菜页就看不到它下面的菜()
    {
        var menu = _db.CreateMenuService();
        var category = menu.Categories().First(c => c.Name == "热菜");

        menu.SetCategoryEnabled(category.Id, false);

        Assert.DoesNotContain(menu.Categories(), c => c.Id == category.Id);
        Assert.Contains(menu.Categories(includeDisabled: true), c => c.Id == category.Id);

        // 菜本身还在文件里（停用分类不等于删菜）
        Assert.NotEmpty(menu.DishesIn(category.Id, includeDisabled: true));
    }
}

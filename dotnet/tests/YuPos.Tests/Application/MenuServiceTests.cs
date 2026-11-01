using YuPos.Application.Menu;
using YuPos.Domain;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Application;

/// <summary>
/// 菜单维护：分类与菜品。
///
/// <para>
/// <b>重点守两条</b>：
/// </para>
/// <list type="number">
///   <item><b>卖过的菜不能删</b> —— 订单明细里有 <c>dish_id</c>，
///     删掉会让历史单据的引用悬空（"这道菜卖过多少"这类统计就断了）；</item>
///   <item><b>同分类内不许同名</b> —— 库里有唯一索引兜底，
///     但那里报的是英文约束错误，界面没法看，所以服务层要先拦。</item>
/// </list>
/// </summary>
public class MenuServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public MenuServiceTests()
    {
        _db.CreateService();

        // TempDatabase 预置了一份示例菜单（热菜 / 小炒肉 / 米饭）。
        // 这里是"菜单维护"的用例，从空菜单开始才说得清 ——
        // 否则每个用例都得绕开预置数据，断言也会被它带偏。
        foreach (var dish in _db.Repositories.Dishes.All())
        {
            _db.Repositories.Dishes.Delete(dish.Id);
        }

        foreach (var category in _db.Repositories.Categories.All())
        {
            _db.Repositories.Categories.Delete(category.Id);
        }

        _menu = new MenuService(_db.Repositories);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly MenuService _menu;

    // ─────────────────────────── 分类 ───────────────────────────

    [Fact]
    public void 新增分类后排序号递增()
    {
        var a = _menu.AddCategory("热菜");
        var b = _menu.AddCategory("凉菜");

        Assert.True(b.SortNo > a.SortNo);
        Assert.Equal(2, _menu.Categories().Count);
    }

    [Fact]
    public void 分类名不能重复也不能为空()
    {
        _menu.AddCategory("热菜");

        Assert.Throws<DomainValidationException>(() => _menu.AddCategory("热菜"));
        Assert.Throws<DomainValidationException>(() => _menu.AddCategory("   "));
    }

    [Fact]
    public void 停用的分类默认不出现在列表里()
    {
        var category = _menu.AddCategory("热菜");
        _menu.SetCategoryEnabled(category.Id, false);

        Assert.Empty(_menu.Categories());
        Assert.Single(_menu.Categories(includeDisabled: true));
    }

    /// <summary>分类下面还有菜就不让删 —— 否则会连带一屏菜消失。</summary>
    [Fact]
    public void 分类下有菜时不能删除()
    {
        var category = _menu.AddCategory("热菜");
        _menu.AddDish(category.Id, "小炒肉", 2800);

        var ex = Assert.Throws<DomainStateException>(() => _menu.DeleteCategory(category.Id));
        Assert.Contains("还有 1 道菜", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 空分类可以删除()
    {
        var category = _menu.AddCategory("临时分类");
        _menu.DeleteCategory(category.Id);

        Assert.Empty(_menu.Categories());
    }

    [Fact]
    public void 分类可以上下移动()
    {
        var a = _menu.AddCategory("甲");
        var b = _menu.AddCategory("乙");

        _menu.MoveCategory(b.Id, -1);

        Assert.Equal(b.Id, _menu.Categories()[0].Id);
        Assert.Equal(a.Id, _menu.Categories()[1].Id);
    }

    [Fact]
    public void 移到头不会越界()
    {
        var a = _menu.AddCategory("甲");
        _menu.AddCategory("乙");

        _menu.MoveCategory(a.Id, -1);   // 已经在最前

        Assert.Equal(a.Id, _menu.Categories()[0].Id);
    }

    // ─────────────────────────── 菜品 ───────────────────────────

    [Fact]
    public void 新增菜品带上单位与是否送厨房()
    {
        var category = _menu.AddCategory("酒水");
        var dish = _menu.AddDish(category.Id, "冰镇啤酒", 800, unit: "瓶", printKitchen: false);

        Assert.Equal("瓶", dish.Unit);
        Assert.False(dish.PrintKitchen);
        Assert.Equal(800, dish.PriceCent);
    }

    [Fact]
    public void 同一分类内菜名不能重复()
    {
        var category = _menu.AddCategory("热菜");
        _menu.AddDish(category.Id, "小炒肉", 2800);

        var ex = Assert.Throws<DomainValidationException>(() => _menu.AddDish(category.Id, "小炒肉", 3000));
        Assert.Contains("已经有", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 不同分类可以有同名菜()
    {
        var hot = _menu.AddCategory("热菜");
        var cold = _menu.AddCategory("凉菜");

        _menu.AddDish(hot.Id, "特色菜", 2800);
        _menu.AddDish(cold.Id, "特色菜", 1800);   // 不报错

        Assert.Equal(2, _menu.AllDishes().Count);
    }

    [Fact]
    public void 改名后与同分类已有菜重名要拦住()
    {
        var category = _menu.AddCategory("热菜");
        _menu.AddDish(category.Id, "小炒肉", 2800);
        var other = _menu.AddDish(category.Id, "拍黄瓜", 1200);

        Assert.Throws<DomainValidationException>(() =>
            _menu.UpdateDish(other.Id, "小炒肉", 1200, "份", true));
    }

    [Fact]
    public void 售价不能为负()
    {
        var category = _menu.AddCategory("热菜");
        Assert.Throws<DomainValidationException>(() => _menu.AddDish(category.Id, "白送", -1));
    }

    /// <summary>售价 0 是允许的：赠品、按位收费的配菜。</summary>
    [Fact]
    public void 售价可以为零()
    {
        var category = _menu.AddCategory("其他");
        var dish = _menu.AddDish(category.Id, "赠品", 0);

        Assert.Equal(0, dish.PriceCent);
    }

    [Fact]
    public void 单位不能为空()
    {
        var category = _menu.AddCategory("热菜");
        Assert.Throws<DomainValidationException>(() => _menu.AddDish(category.Id, "小炒肉", 2800, unit: "  "));
    }

    [Fact]
    public void 改价改的是原行菜品id不变()
    {
        var category = _menu.AddCategory("热菜");
        var dish = _menu.AddDish(category.Id, "小炒肉", 2800);

        _menu.UpdateDish(dish.Id, "小炒肉（大份）", 3600, "份", true);

        var after = _db.Repositories.Dishes.GetByKey(dish.Id)!;
        Assert.Equal(3600, after.PriceCent);
        Assert.Equal("小炒肉（大份）", after.Name);
    }

    [Fact]
    public void 菜品可以换分类()
    {
        var hot = _menu.AddCategory("热菜");
        var cold = _menu.AddCategory("凉菜");
        var dish = _menu.AddDish(hot.Id, "拍黄瓜", 1200);

        _menu.MoveDishToCategory(dish.Id, cold.Id);

        Assert.Empty(_menu.DishesIn(hot.Id));
        Assert.Single(_menu.DishesIn(cold.Id));
    }

    [Fact]
    public void 换分类时目标分类已有同名菜要拦住()
    {
        var hot = _menu.AddCategory("热菜");
        var cold = _menu.AddCategory("凉菜");
        _menu.AddDish(cold.Id, "特色菜", 1800);
        var dish = _menu.AddDish(hot.Id, "特色菜", 2800);

        Assert.Throws<DomainValidationException>(() => _menu.MoveDishToCategory(dish.Id, cold.Id));
    }

    // ─────────────────── 卖过的菜不能删（关键守卫） ───────────────────

    /// <summary>
    /// **卖出过的菜只能停用、不能删除**。
    /// </summary>
    /// <remarks>
    /// 订单明细里有 <c>dish_id</c> 外键，删掉会让历史单据引用悬空。
    /// 报错要说清"卖过几次"并给出可行办法（停用），而不是一句约束错误。
    /// </remarks>
    [Fact]
    public void 卖出过的菜不能删除只能停用()
    {
        var category = _menu.AddCategory("热菜");
        var dish = _menu.AddDish(category.Id, "小炒肉", 2800);

        // 卖一次
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(_db.Repositories.Dishes.GetByKey(dish.Id)!, qty: 1, categoryName: "热菜");
        _db.Orders.CreateOrder(cart, _db.OperatorId);

        var ex = Assert.Throws<DomainStateException>(() => _menu.DeleteDish(dish.Id));
        Assert.Contains("卖出过", ex.Message, StringComparison.Ordinal);
        Assert.Contains("停用", ex.Message, StringComparison.Ordinal);

        // 停用是可以的，而且历史订单完好
        _menu.SetDishEnabled(dish.Id, false);
        Assert.Empty(_menu.DishesIn(category.Id));
        Assert.Single(_menu.DishesIn(category.Id, includeDisabled: true));
        Assert.Single(_db.Repositories.OrderItems.All());
    }

    [Fact]
    public void 没卖过的菜可以删除()
    {
        var category = _menu.AddCategory("热菜");
        var dish = _menu.AddDish(category.Id, "还没卖过", 2800);

        _menu.DeleteDish(dish.Id);

        Assert.Empty(_menu.DishesIn(category.Id));
    }

    // ─────────────────────────── 金额解析 ───────────────────────────

    [Theory]
    [InlineData("28", 2800)]
    [InlineData("28.5", 2850)]
    [InlineData("28.50", 2850)]
    [InlineData("0", 0)]
    [InlineData("128.88", 12888)]
    public void 售价文本能正确转成分(string text, long expected)
    {
        Assert.True(MenuService.TryParseYuan(text, out var cents));
        Assert.Equal(expected, cents);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("28.567")]     // 超过两位小数：宁可让用户改，也不悄悄改他的钱
    [InlineData("999999")]
    public void 非法售价文本被拒绝(string text)
    {
        Assert.False(MenuService.TryParseYuan(text, out var cents));
        Assert.Equal(0, cents);
    }

    [Fact]
    public void 助记码与备注留空时存为null()
    {
        var category = _menu.AddCategory("热菜");
        var dish = _menu.AddDish(category.Id, "小炒肉", 2800, code: "  ", remark: "");

        Assert.Null(dish.Code);
        Assert.Null(dish.Remark);
    }

    [Fact]
    public void 排序号在新增与移动后保持稳定()
    {
        var category = _menu.AddCategory("热菜");
        var a = _menu.AddDish(category.Id, "甲", 100);
        var b = _menu.AddDish(category.Id, "乙", 200);

        Assert.Equal([a.Id, b.Id], _menu.DishesIn(category.Id).Select(d => d.Id).ToArray());

        _menu.MoveDish(b.Id, -1);

        Assert.Equal([b.Id, a.Id], _menu.DishesIn(category.Id).Select(d => d.Id).ToArray());
    }
}

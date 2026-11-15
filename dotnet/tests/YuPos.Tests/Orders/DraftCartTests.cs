using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 点单购物车。收银台最高频的操作都在这里，规则错一条就是天天出错。
/// </summary>
public class DraftCartTests
{
    private static Dish MakeDish(long id, string name, long priceCent, bool enabled = true, bool printKitchen = true) =>
        new()
        {
            Id = id,
            CategoryId = 1,
            Name = name,
            PriceCent = priceCent,
            IsEnabled = enabled,
            PrintKitchen = printKitchen,
            CreatedAt = "2026-10-31 12:00:00"
        };

    [Fact]
    public void 新购物车是空的()
    {
        var cart = new DraftCart();

        Assert.True(cart.IsEmpty);
        Assert.Empty(cart.Lines);
        Assert.Equal(0, cart.TotalCent);
        Assert.Equal(0, cart.TotalQty);
    }

    [Fact]
    public void 加入菜品后金额与件数正确()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(1, "小炒肉", 2800), qty: 2);
        cart.AddDish(MakeDish(2, "米饭", 300), qty: 3);

        Assert.Equal(2, cart.Lines.Count);
        Assert.Equal(5, cart.TotalQty);
        Assert.Equal(2800 * 2 + 300 * 3, cart.TotalCent);
    }

    /// <summary>
    /// **同菜同备注合并成一行、数量累加**（用户 2026-11-01 定稿）。
    /// </summary>
    /// <remarks>
    /// 收银台最常见的动作是"这个再来一份"，每次点都新起一行会让核对变成数行数。
    /// （中途试过"一份一行、带 ①② 编号"，最后改回合并：还是数数量更顺手。）
    /// </remarks>
    [Fact]
    public void 同菜同备注合并成一行数量累加()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);

        cart.AddDish(dish);
        cart.AddDish(dish);
        cart.AddDish(dish, qty: 2);

        Assert.Single(cart.Lines);
        Assert.Equal(4, cart.Lines[0].Qty);
        Assert.Equal(2800 * 4, cart.TotalCent);
    }

    /// <summary>同菜同备注返回的是同一行 —— 界面靠它把数量加在原行上。</summary>
    [Fact]
    public void 同菜同备注返回同一行()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);

        var first = cart.AddDish(dish);
        var again = cart.AddDish(dish);

        Assert.Equal(first.LineId, again.LineId);
    }

    /// <summary>备注不同是两道做法，不能合并。</summary>
    [Fact]
    public void 同菜不同备注也合并成一行()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);

        cart.AddDish(dish, remark: "少辣");
        cart.AddDish(dish, remark: "不要辣");
        cart.AddDish(dish);

        Assert.Single(cart.Lines);
        Assert.Equal(3, cart.Lines[0].Qty);
        Assert.Equal(2800 * 3, cart.TotalCent);

        // **已有备注不被后续点击覆盖**：写好的要求不能被悄悄抹掉
        Assert.Equal("少辣", cart.Lines[0].Remark);
    }

    /// <summary>原来没有备注时，合并进来带的备注会填上。</summary>
    [Fact]
    public void 合并时原来没有备注就填上()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);

        cart.AddDish(dish);
        cart.AddDish(dish, remark: "少辣");

        Assert.Single(cart.Lines);
        Assert.Equal(2, cart.Lines[0].Qty);
        Assert.Equal("少辣", cart.Lines[0].Remark);
    }

    /// <summary>备注两侧空白会被去掉后存下来（存进库的是干净文本）。</summary>
    [Fact]
    public void 备注两侧空白被去掉后仍算同一种做法()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);

        cart.AddDish(dish, remark: "少辣");
        cart.AddDish(dish, remark: "  少辣  ");

        Assert.Single(cart.Lines);
        Assert.Equal("少辣", cart.Lines[0].Remark);
        Assert.Equal(2, cart.Lines[0].Qty);
    }

    [Fact]
    public void 停售菜品不能加入()
    {
        var cart = new DraftCart();

        var ex = Assert.Throws<DomainValidationException>(
            () => cart.AddDish(MakeDish(1, "下架菜", 1000, enabled: false)));

        Assert.Contains("已停售", ex.Message, StringComparison.Ordinal);
        Assert.True(cart.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void 数量必须为正(long qty)
    {
        var cart = new DraftCart();

        Assert.Throws<DomainValidationException>(() => cart.AddDish(MakeDish(1, "小炒肉", 2800), qty));
    }

    [Fact]
    public void 临时菜品置顶且不进厨房()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(1, "小炒肉", 2800));
        cart.AddDish(MakeDish(2, "米饭", 300));
        cart.AddCustomDish("老板特调", 8888);

        Assert.Equal("老板特调", cart.Lines[0].DishName);
        Assert.True(cart.Lines[0].IsCustom);
        Assert.False(cart.Lines[0].PrintKitchen);
        Assert.Null(cart.Lines[0].DishId);
    }

    [Fact]
    public void 后加的临时菜品排在先加的之前()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(1, "小炒肉", 2800));
        cart.AddCustomDish("第一个特调", 100);
        cart.AddCustomDish("第二个特调", 200);

        Assert.Equal("第二个特调", cart.Lines[0].DishName);
        Assert.Equal("第一个特调", cart.Lines[1].DishName);
        Assert.Equal("小炒肉", cart.Lines[2].DishName);
    }

    [Fact]
    public void 普通菜保持加入顺序()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(1, "第一", 100));
        cart.AddDish(MakeDish(2, "第二", 100));
        cart.AddDish(MakeDish(3, "第三", 100));

        Assert.Equal(["第一", "第二", "第三"], cart.Lines.Select(l => l.DishName));
    }

    [Fact]
    public void 临时菜品校验名称与金额()
    {
        var cart = new DraftCart();

        Assert.Throws<DomainValidationException>(() => cart.AddCustomDish("  ", 100));
        Assert.Throws<DomainValidationException>(() => cart.AddCustomDish("特调", -1));
        Assert.Throws<DomainValidationException>(() => cart.AddCustomDish("特调", 100, qty: 0));
    }

    /// <summary>
    /// 0 元临时菜必须被拒 —— 它原来是"合法"的，于是输入解析失败兜 0 时
    /// 会静默白送一份菜，而且账面完全正常（明细就是 0.00）。
    /// </summary>
    [Fact]
    public void 临时菜品金额为零必须拒绝()
    {
        var cart = new DraftCart();

        var ex = Assert.Throws<DomainValidationException>(() => cart.AddCustomDish("赠送小菜", 0));

        Assert.Contains("金额必须大于 0", ex.Message, StringComparison.Ordinal);
        Assert.Empty(cart.Lines);
    }

    [Fact]
    public void 改数量()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(MakeDish(1, "小炒肉", 2800), qty: 1);

        cart.ChangeQty(line.LineId, 5);

        Assert.Equal(5, cart.Lines[0].Qty);
        Assert.Equal(2800 * 5, cart.TotalCent);
    }

    [Fact]
    public void 数量改为零等于删除该行()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(MakeDish(1, "小炒肉", 2800));

        cart.ChangeQty(line.LineId, 0);

        Assert.True(cart.IsEmpty);
    }

    [Fact]
    public void 删除一行()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(MakeDish(1, "小炒肉", 2800));
        cart.AddDish(MakeDish(2, "米饭", 300));

        Assert.True(cart.Remove(line.LineId));
        Assert.Single(cart.Lines);
        Assert.Equal("米饭", cart.Lines[0].DishName);
    }

    [Fact]
    public void 删除不存在的行返回false()
    {
        var cart = new DraftCart();

        Assert.False(cart.Remove(999));
    }

    [Fact]
    public void 操作不存在的行报错()
    {
        var cart = new DraftCart();

        Assert.Throws<DomainNotFoundException>(() => cart.ChangeQty(999, 1));
    }

    [Fact]
    public void 清空菜品但保留桌号()
    {
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(MakeDish(1, "小炒肉", 2800));

        cart.ClearLinesOnly();

        Assert.True(cart.IsEmpty);
        Assert.Equal("6", cart.TableNo);
    }

    [Fact]
    public void 桌号会规范化()
    {
        var cart = new DraftCart();
        cart.SetTable("  12  ");

        Assert.Equal("12", cart.TableNo);
    }

    [Fact]
    public void 非法桌号被拒绝()
    {
        var cart = new DraftCart();

        // 中间带空格的桌号在筛选、小票对齐、按桌统计里都是麻烦
        Assert.Throws<DomainValidationException>(() => cart.SetTable("包间 1"));
    }

    [Fact]
    public void 文本桌号也能开台()
    {
        // 「包间1」是程序默认数据里的桌名，必须能开台（2026-11-15 修）
        var cart = new DraftCart();
        cart.SetTable("包间1");

        Assert.Equal("包间1", cart.TableNo);
        Assert.Equal("包间1", TableNumber.Display(cart.TableNo));
    }

    [Fact]
    public void 桌号留空表示打包带走()
    {
        var cart = new DraftCart();
        cart.SetTable(null);

        Assert.Null(cart.TableNo);
        Assert.Equal("打包带走", TableNumber.Display(cart.TableNo));
    }

    [Fact]
    public void 人数不能为负()
    {
        var cart = new DraftCart();

        Assert.Throws<DomainValidationException>(() => cart.SetPeopleCount(-1));
    }

    [Fact]
    public void 备注空白视为无()
    {
        var cart = new DraftCart();
        cart.SetRemark("   ");

        Assert.Null(cart.Remark);

        cart.SetRemark("  先上凉菜  ");
        Assert.Equal("先上凉菜", cart.Remark);
    }

    [Fact]
    public void 空车不能开单()
    {
        var cart = new DraftCart();

        var ex = Assert.Throws<DomainValidationException>(() => cart.EnsureValidForCheckout());
        Assert.Contains("至少选择", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 合计为 0 的购物车不能开单。
    /// </summary>
    /// <remarks>
    /// 0 元临时菜现在会被拒（见 <see cref="临时菜品金额为零必须拒绝"/>），
    /// 所以"合计 0"的唯一来源就是空车 —— 这条断言因此并到了空车守卫上，
    /// 保留它是为了守住"金额必须大于 0"这道业务底线。
    /// </remarks>
    [Fact]
    public void 金额为零的购物车不能开单()
    {
        var cart = new DraftCart();

        Assert.Equal(0, cart.TotalCent);

        var ex = Assert.Throws<DomainValidationException>(() => cart.EnsureValidForCheckout());
        Assert.Contains("至少选择", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 转化后的明细行带齐快照字段()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(7, "小炒肉", 2800), qty: 2, remark: "少辣", categoryName: "热菜");
        cart.AddCustomDish("老板特调", 8888);

        var rows = cart.ToOrderItems();

        var normal = rows.Single(r => !r.IsCustom);
        Assert.Equal(7, normal.DishId);
        Assert.Equal("小炒肉", normal.DishName);
        Assert.Equal("热菜", normal.CategoryName);
        Assert.Equal(2800, normal.PriceCent);
        Assert.Equal(2, normal.Qty);
        Assert.Equal(5600, normal.AmountCent);
        Assert.Equal("少辣", normal.Remark);
        Assert.True(normal.PrintKitchen);
        Assert.Equal(ItemChangeType.Normal, normal.ChangeType);
        Assert.Equal(0, normal.Seq);

        var custom = rows.Single(r => r.IsCustom);
        Assert.True(custom.Seq < 0, "临时菜品应用负数 seq 置顶");
        Assert.False(custom.PrintKitchen);
        Assert.Null(custom.DishId);
    }

    [Fact]
    public void 多个临时菜品按倒序拿到递增的负seq()
    {
        var cart = new DraftCart();
        cart.AddDish(MakeDish(1, "小炒肉", 2800));
        cart.AddCustomDish("特调A", 100);
        cart.AddCustomDish("特调B", 200);

        var rows = cart.ToOrderItems();
        var customSeqs = rows.Where(r => r.IsCustom).Select(r => r.Seq).ToArray();

        Assert.Equal(2, customSeqs.Length);
        Assert.All(customSeqs, s => Assert.True(s < 0));
        Assert.Equal(customSeqs.Length, customSeqs.Distinct().Count());
    }

    /// <summary>
    /// 购物车的行可以按行标识精确操作 —— 这是"同菜不同备注两行"能分别改数量的前提。
    /// </summary>
    [Fact]
    public void 行标识唯一且可用于精确操作()
    {
        var cart = new DraftCart();
        var dish = MakeDish(1, "小炒肉", 2800);
        var a = cart.AddDish(dish, remark: "少辣");
        var b = cart.AddDish(MakeDish(2, "米饭", 300));

        Assert.NotEqual(a.LineId, b.LineId);
        Assert.Equal(2, cart.Lines.Select(l => l.LineId).Distinct().Count());

        cart.ChangeQty(b.LineId, 3);

        Assert.Equal(1, cart.Lines.Single(l => l.LineId == a.LineId).Qty);
        Assert.Equal(3, cart.Lines.Single(l => l.LineId == b.LineId).Qty);
    }
}

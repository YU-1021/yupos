using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 优惠收款（用户 2026-11-01 要求）。
/// </summary>
/// <remarks>
/// <para>
/// 实收可以少于应收（让价），但不能多于应收 ——
/// **多收的是找零，不是优惠**：顾客给 100 收 88 的单，实收该记 88。
/// 把 100 记成实收会把营业额抬高，对账时怎么都对不上。
/// </para>
/// <para>
/// 支付流水与订单的 <c>paid_cent</c> 都必须记**实收**：
/// 那是真正进抽屉的钱，汇总与对账都靠它。
/// </para>
/// </remarks>
public class CheckoutDiscountTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public CheckoutDiscountTests() => _db.CreateService();

    public void Dispose() => _db.Dispose();

    private Order Open(long qty = 2)
    {
        var cart = new Domain.Orders.DraftCart();
        cart.SetTable("6");
        cart.AddDish(_db.Dish("小炒肉"), qty: qty, categoryName: "热菜");

        return _db.Orders.CreateOrder(cart, _db.OperatorId);
    }

    [Fact]
    public void 不填实收就按应收全额收()
    {
        var order = Open(qty: 2);

        var paid = _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        Assert.Equal(order.TotalCent, paid.PaidCent);
        Assert.Equal(order.TotalCent, paid.TotalCent);
    }

    /// <summary>填较小的数 = 给优惠：订单与流水都记实收。</summary>
    [Fact]
    public void 实收少于应收就是优惠()
    {
        var order = Open(qty: 2);          // 2 × 2800 = 5600
        var discounted = 5000L;

        var paid = _db.Orders.CheckoutCash(order.Id, _db.OperatorId, discounted);

        Assert.Equal(discounted, paid.PaidCent);
        Assert.Equal(order.TotalCent, paid.TotalCent);          // 应收不变
        Assert.Equal(order.TotalCent - discounted, order.TotalCent - paid.PaidCent);

        // 流水记的是实收（真正进抽屉的钱）
        var tx = Assert.Single(_db.Repositories.PayTransactions.All());
        Assert.Equal(discounted, tx.AmountCent);
    }

    /// <summary>
    /// **实收大于应收要报错**：多出来的是找零，不是优惠。
    /// </summary>
    /// <remarks>
    /// 若放行，营业额会被抬高（顾客给 100、单 88，却记了 100 的收入），
    /// 对账时怎么都对不上。
    /// </remarks>
    [Fact]
    public void 实收大于应收会被拦住()
    {
        var order = Open(qty: 2);

        var ex = Assert.Throws<DomainValidationException>(
            () => _db.Orders.CheckoutCash(order.Id, _db.OperatorId, order.TotalCent + 1000));

        Assert.Contains("找零", ex.Message, StringComparison.Ordinal);

        // 拦住之后订单必须还没被结账（不能留个半死不活的状态）
        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);
    }

    [Fact]
    public void 实收为零或负数会被拦住()
    {
        var order = Open(qty: 1);

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.CheckoutCash(order.Id, _db.OperatorId, 0));

        Assert.Throws<DomainValidationException>(
            () => _db.Orders.CheckoutCash(order.Id, _db.OperatorId, -100));

        Assert.Equal(OrderStatus.Pending, _db.Orders.GetDetail(order.Id)!.Order.Status);
    }

    [Fact]
    public void 实收等于应收就是没优惠()
    {
        var order = Open(qty: 2);

        var paid = _db.Orders.CheckoutCash(order.Id, _db.OperatorId, order.TotalCent);

        Assert.Equal(order.TotalCent, paid.PaidCent);
    }
}

/// <summary>金额文本解析（收银台手输实收金额）。</summary>
/// <remarks>
/// 收银台上输错一个字就是钱错，所以只收纯数字：货币符号、单位、"优惠"之类一律不收。
/// </remarks>
public class MoneyParseTests
{
    [Theory]
    [InlineData("88", 8800)]
    [InlineData("88.5", 8850)]
    [InlineData("88.50", 8850)]
    [InlineData("0.01", 1)]
    [InlineData(" 128 ", 12800)]
    [InlineData("８８", 8800)]      // 全角数字手输时很常见
    [InlineData("88．5", 8850)]     // 全角小数点
    public void 能读懂正常输入(string text, long expected)
    {
        Assert.True(Money.TryParseYuan(text, out var cents));
        Assert.Equal(expected, cents);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("￥88")]      // 带符号不收：让收银员重输比猜安全
    [InlineData("88元")]
    [InlineData("优惠10")]
    [InlineData("abc")]
    [InlineData("88.123")]    // 分是最小单位，第三位没法表示
    public void 读不懂的输入一律拒绝(string? text)
    {
        Assert.False(Money.TryParseYuan(text, out _));
    }
}

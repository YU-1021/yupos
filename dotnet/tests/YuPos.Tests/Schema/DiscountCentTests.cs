using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain;

namespace YuPos.Tests.Schema;

/// <summary>
/// v5：<c>discount_cent</c>（让价）落库与历史回填（店主 2026-11-15 定稿）。
/// </summary>
/// <remarks>
/// <para>
/// 定稿口径：**实收必须小于等于应收，差额就是让了多少**。
/// 优惠原来只是这个差值（没有字段、没有原因），商店月底想知道"让了多少价"
/// 只能自己拿应收减实收。
/// </para>
/// <para>
/// 反向验证点：把 <c>MarkPaid</c> 里的 <c>DiscountCent</c> 赋值删掉，
/// "收款时把让价落库"必红。
/// </para>
/// </remarks>
public class DiscountCentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "disc-" + Guid.NewGuid().ToString("N"));

    public DiscountCentTests() => Directory.CreateDirectory(_dir);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "测试清理：临时目录删不掉不该让测试失败。")]
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch
        {
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>实收小于应收 → 差额记成让价。</summary>
    [Fact]
    public void 收款时把让价落库()
    {
        var file = Path.Combine(_dir, "discount.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);
        DatabaseMigrator.Migrate(connection);

        var repos = new YuPos.Data.Repositories.Repositories(connection);

        var service = new YuPos.Application.Orders.OrderService(repos, () => new DateTime(2026, 11, 15, 12, 0, 0));

        var order = service.CreateOrder(
            Cart(repos),
            operatorId: 1);

        // 应收 28.00，实收 25.00 → 让价 3.00（300 分）
        var paid = service.CheckoutCash(order.Id, operatorId: 1, paidCent: 2500);

        Assert.Equal(2800, paid.TotalCent);
        Assert.Equal(2500, paid.PaidCent);
        Assert.Equal(300, paid.DiscountCent);

        // 落库了，不只是内存里对
        var reloaded = repos.Orders.GetByKey(order.Id)!;
        Assert.Equal(300, reloaded.DiscountCent);
    }

    /// <summary>全额收款 → 让价 0（不是"应收 - 0"）。</summary>
    [Fact]
    public void 全额收款时让价为零()
    {
        var file = Path.Combine(_dir, "nodiscount.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);
        DatabaseMigrator.Migrate(connection);

        var repos = new YuPos.Data.Repositories.Repositories(connection);
        var service = new YuPos.Application.Orders.OrderService(repos, () => new DateTime(2026, 11, 15, 12, 0, 0));

        var order = service.CreateOrder(Cart(repos), operatorId: 1);
        var paid = service.CheckoutCash(order.Id, operatorId: 1);

        Assert.Equal(0, paid.DiscountCent);
    }

    /// <summary>实收大于应收被拒绝（多收的是找零，不是优惠）。</summary>
    [Fact]
    public void 实收大于应收被拒绝()
    {
        var file = Path.Combine(_dir, "overpaid.db");

        using var connection = SqliteDatabaseFactory.OpenReadWrite(file);
        DatabaseMigrator.Migrate(connection);

        var repos = new YuPos.Data.Repositories.Repositories(connection);
        var service = new YuPos.Application.Orders.OrderService(repos, () => new DateTime(2026, 11, 15, 12, 0, 0));

        var order = service.CreateOrder(Cart(repos), operatorId: 1);

        var ex = Assert.Throws<DomainValidationException>(
            () => service.CheckoutCash(order.Id, operatorId: 1, paidCent: 3000));

        Assert.Contains("找零", ex.Message, StringComparison.Ordinal);
    }

    private static YuPos.Domain.Orders.DraftCart Cart(YuPos.Data.Repositories.Repositories repos)
    {
        // 用第一道现成菜（28 元的测试标配）
        var dish = YuPos.Data.Files.MenuFile.DefaultDocument().Dishes[0];

        var cart = new YuPos.Domain.Orders.DraftCart();
        cart.SetTable("1");
        cart.SetPeopleCount(2);
        cart.AddDish(new YuPos.Domain.Entities.Dish
        {
            Id = dish.Id,
            CategoryId = dish.CategoryId,
            Name = dish.Name,
            PriceCent = Money.TryParseYuan(dish.PriceYuan, out var cents) ? cents : 0,
            Unit = dish.Unit,
            PrintKitchen = true,
            IsEnabled = true
        });

        _ = repos;
        return cart;
    }
}

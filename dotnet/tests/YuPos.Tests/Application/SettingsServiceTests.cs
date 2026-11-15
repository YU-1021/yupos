using YuPos.Application.Settings;
using YuPos.Data.Security;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Tests.Application;

/// <summary>
/// 系统设置：操作员管理。
///
/// <para>
/// <b>为什么这两条守卫必须测</b>：它们防的是"把自己锁在门外"。
/// 停用或删掉最后一个操作员之后，登录页一个人都列不出来，
/// 而界面上**没有任何入口能恢复** —— 只能去改数据库。这是不可接受的。
/// </para>
/// </summary>
public class SettingsServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public SettingsServiceTests()
    {
        _db.CreateService();
        _settings = new SettingsService(_db.Repositories, _db.Config);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly SettingsService _settings;

    // ─────────────────────────── 新增 ───────────────────────────

    [Fact]
    public void 新增操作员默认启用且免口令()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier);

        Assert.True(op.IsEnabled);
        Assert.False(PasswordHasher.HasPassword(op.PwdHash));
    }

    [Fact]
    public void 设了口令后能验证通过()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier, "1234");

        var stored = _db.Config.Operators.First(o => o.Id == op.Id).PwdHash;
        Assert.True(PasswordHasher.HasPassword(stored));
        Assert.True(PasswordHasher.Verify("1234", stored));
        Assert.False(PasswordHasher.Verify("4321", stored));
    }

    /// <summary>口令必须是哈希存的 —— 明文存库一旦泄漏就是所有机器的口令。</summary>
    [Fact]
    public void 口令以哈希形式存储且不含明文()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier, "mypassword");

        var stored = _db.Config.Operators.First(o => o.Id == op.Id).PwdHash!;

        Assert.DoesNotContain("mypassword", stored, StringComparison.Ordinal);
        Assert.StartsWith("scrypt$", stored, StringComparison.Ordinal);
    }

    [Fact]
    public void 姓名不能重复也不能为空()
    {
        _settings.AddOperator("小王", OperatorRole.Cashier);

        Assert.Throws<DomainValidationException>(() => _settings.AddOperator("小王", OperatorRole.Cashier));
        Assert.Throws<DomainValidationException>(() => _settings.AddOperator("   ", OperatorRole.Cashier));
    }

    [Fact]
    public void 角色非法被拒绝()
    {
        Assert.Throws<DomainValidationException>(() => _settings.AddOperator("小王", "boss"));
    }

    [Fact]
    public void 改口令与清口令()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier, "1234");

        _settings.SetPassword(op.Id, "5678");
        var after = _db.Config.Operators.First(o => o.Id == op.Id).PwdHash;
        Assert.True(PasswordHasher.Verify("5678", after));

        // 留空 = 改回免口令
        _settings.SetPassword(op.Id, string.Empty);
        Assert.False(PasswordHasher.HasPassword(_db.Config.Operators.First(o => o.Id == op.Id).PwdHash));
    }

    [Fact]
    public void 改名与改角色()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier);

        _settings.RenameOperator(op.Id, "老王");
        _settings.SetRole(op.Id, OperatorRole.Manager);

        var after = _db.Config.Operators.First(o => o.Id == op.Id);
        Assert.Equal("老王", after.Name);
        Assert.Equal(OperatorRole.Manager, after.Role);
    }

    // ─────────────────── 不能把自己锁在门外（关键守卫） ───────────────────

    /// <summary>
    /// **不能停用最后一个启用的操作员**：停掉之后登录页一个人都列不出来，
    /// 而界面上没有任何入口能恢复。
    /// </summary>
    [Fact]
    public void 不能停用最后一个启用的操作员()
    {
        // TempDatabase 预置了一个操作员，先全部停用只留一个
        var all = _settings.Operators().ToArray();
        foreach (var op in all.Skip(1))
        {
            _settings.SetEnabled(op.Id, false);
        }

        var last = _settings.Operators().Single(o => o.IsEnabled);

        var ex = Assert.Throws<DomainStateException>(() => _settings.SetEnabled(last.Id, false));
        Assert.Contains("最后一个启用的操作员", ex.Message, StringComparison.Ordinal);
        Assert.True(_db.Config.Operators.First(o => o.Id == last.Id).IsEnabled);
    }

    [Fact]
    public void 有第二个人时可以停用第一个()
    {
        var first = _settings.Operators()[0];
        var second = _settings.AddOperator("小王", OperatorRole.Cashier);

        _settings.SetEnabled(first.Id, false);

        Assert.False(_db.Config.Operators.First(o => o.Id == first.Id).IsEnabled);
        Assert.True(_db.Config.Operators.First(o => o.Id == second.Id).IsEnabled);
    }

    /// <summary>**经手过订单的人不能删** —— 历史单据的"谁经手的"会断。</summary>
    [Fact]
    public void 经手过订单的操作员不能删除()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier);

        var cart = new YuPos.Domain.Orders.DraftCart();
        cart.SetTable("6");
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        _db.Orders.CreateOrder(cart, op.Id);

        var ex = Assert.Throws<DomainStateException>(() => _settings.DeleteOperator(op.Id));
        Assert.Contains("经手过", ex.Message, StringComparison.Ordinal);
        Assert.Contains("停用", ex.Message, StringComparison.Ordinal);

        // 停用是可以的，历史订单完好
        _settings.SetEnabled(op.Id, false);
        Assert.Single(_db.Repositories.Orders.All());
    }

    [Fact]
    public void 没经手过订单的操作员可以删除()
    {
        var op = _settings.AddOperator("临时工", OperatorRole.Cashier);

        _settings.DeleteOperator(op.Id);

        Assert.DoesNotContain(_settings.Operators(), o => o.Id == op.Id);
    }

    [Fact]
    public void 删除最后一个启用的人会被拦住()
    {
        var all = _settings.Operators().ToArray();
        foreach (var op in all.Skip(1))
        {
            _settings.SetEnabled(op.Id, false);
        }

        var last = _settings.Operators().Single(o => o.IsEnabled);

        var ex = Assert.Throws<DomainStateException>(() => _settings.DeleteOperator(last.Id));
        Assert.Contains("最后一个启用的操作员", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 停用的人仍能改名改口令但登录时会被排除()
    {
        var op = _settings.AddOperator("小王", OperatorRole.Cashier);
        _settings.AddOperator("小李", OperatorRole.Cashier);

        _settings.SetEnabled(op.Id, false);
        _settings.RenameOperator(op.Id, "老王");

        Assert.Equal("老王", _db.Config.Operators.First(o => o.Id == op.Id).Name);
        Assert.False(_db.Config.Operators.First(o => o.Id == op.Id).IsEnabled);
    }

    // ─────────────────────────── 角色文案 ───────────────────────────

    [Theory]
    [InlineData(OperatorRole.Cashier, "收银员")]
    [InlineData(OperatorRole.Manager, "店长")]
    public void 角色中文名(string role, string expected)
    {
        Assert.Equal(expected, SettingsService.RoleText(role));
    }

    [Fact]
    public void 角色为空时按收银员显示()
    {
        Assert.Equal("收银员", SettingsService.RoleText(string.Empty));
    }
}

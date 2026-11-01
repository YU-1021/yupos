using YuPos.App.Services;
using YuPos.Data.Security;
using YuPos.Domain;

namespace YuPos.App.Tests;

/// <summary>
/// 登录：一个店铺口令（不再分操作员）。
///
/// <para>
/// <b>为什么"没设口令要直接放行"值得测</b>：如果这条坏了，
/// 单人小店会被一个<b>从没设过的口令</b>挡在门外，
/// 而店主自己也不知道该输什么 —— 只能去删配置文件。这是最坏的失败方式。
/// </para>
/// </summary>
public class SessionServiceTests : IDisposable
{
    private readonly PageLoadTests _host = new();

    public void Dispose()
    {
        _host.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>把口令设成"已设置"状态</summary>
    private static void SetPassword(AppServices services, string password) =>
        services.Settings.App.LoginPasswordHash = PasswordHasher.Hash(password)!;

    [Fact]
    public void 没设口令时直接进入()
    {
        using var services = _host.CreateServicesForTest();

        Assert.False(services.Session.HasPassword);
        Assert.False(services.Session.IsSignedIn);

        var op = services.Session.SignIn();

        Assert.True(services.Session.IsSignedIn);
        Assert.Equal(op.Id, services.Session.RequireOperatorId());
    }

    [Fact]
    public void 没设口令时随便传什么都能进()
    {
        using var services = _host.CreateServicesForTest();

        // 界面上口令框是藏起来的，但万一传了值也不该被拒
        services.Session.SignIn("随便输的");

        Assert.True(services.Session.IsSignedIn);
    }

    [Fact]
    public void 设了口令后必须输对()
    {
        using var services = _host.CreateServicesForTest();
        SetPassword(services, "1234");

        Assert.True(services.Session.HasPassword);

        Assert.Throws<DomainValidationException>(() => services.Session.SignIn("4321"));
        Assert.Throws<DomainValidationException>(() => services.Session.SignIn(null));
        Assert.Throws<DomainValidationException>(() => services.Session.SignIn(string.Empty));
        Assert.False(services.Session.IsSignedIn);

        services.Session.SignIn("1234");
        Assert.True(services.Session.IsSignedIn);
    }

    [Fact]
    public void 输错口令不会让人进去也不会把上一个会话带过来()
    {
        using var services = _host.CreateServicesForTest();
        SetPassword(services, "1234");

        Assert.Throws<DomainValidationException>(() => services.Session.SignIn("错的口令"));

        Assert.False(services.Session.IsSignedIn);
        Assert.Throws<DomainValidationException>(() => services.Session.RequireOperatorId());
    }

    [Fact]
    public void 登出后需要重新登录()
    {
        using var services = _host.CreateServicesForTest();
        SetPassword(services, "1234");

        services.Session.SignIn("1234");
        services.Session.SignOut();

        Assert.False(services.Session.IsSignedIn);
        Assert.Equal("未登录", services.Session.DisplayName);
    }

    /// <summary>
    /// **隐含操作员**：界面上不让人选，但单据必须有经手人。
    /// </summary>
    [Fact]
    public void 登录后用第一个启用的操作员记经手人()
    {
        using var services = _host.CreateServicesForTest();

        var expected = services.Repositories.Operators.All()
            .Where(o => o.IsEnabled)
            .OrderBy(o => o.Id)
            .First();

        var op = services.Session.SignIn();

        Assert.Equal(expected.Id, op.Id);
        Assert.Equal(expected.Name, services.Session.DisplayName);
    }

    [Fact]
    public void 一个可用的操作员都没有时登录会明确报错()
    {
        using var services = _host.CreateServicesForTest();

        foreach (var op in services.Repositories.Operators.All())
        {
            op.IsEnabled = false;
            services.Repositories.Operators.Update(op, op.Id);
        }

        // 宁可明确报错，也不要凭空造一个操作员 ——
        // 那样对账时会查不出这张单是谁经手的
        var ex = Assert.Throws<DomainValidationException>(() => services.Session.SignIn());
        Assert.Contains("没有可用的操作员", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 会话变化会通知界面()
    {
        using var services = _host.CreateServicesForTest();

        var count = 0;
        services.Session.Changed += () => count++;

        services.Session.SignIn();
        Assert.Equal(1, count);

        services.Session.SignOut();
        Assert.Equal(2, count);
    }
}

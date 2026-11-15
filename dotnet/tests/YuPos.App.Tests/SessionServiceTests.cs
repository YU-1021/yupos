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

        var expected = services.Config.Operators.Select(YuPos.Data.Files.AppConfigFile.ToEntity)
            .Where(o => o.IsEnabled)
            .OrderBy(o => o.Id)
            .First();

        var op = services.Session.SignIn();

        Assert.Equal(expected.Id, op.Id);
        Assert.Equal(expected.Name, services.Session.DisplayName);
    }

    /// <summary>
    /// **停用最后一个可用操作员必须被拒绝**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原来能停用，然后 <c>SignIn</c> 抛"没有可用的操作员，请重新初始化数据
    /// （删除数据库文件后重启）"—— 而操作员在配置文件里，删库毫无作用：
    /// 进不去设置页、也没法自助恢复，现场变成死锁。
    /// 现在在写入配置时就拦住（<c>AppConfigFile.Parse</c> 的业务不变量），
    /// 界面上那条"至少留一个启用的人"的规则才算真的兜住。
    /// </para>
    /// <para>
    /// 反向验证点：删掉 <c>AppConfigFile.Parse</c> 里"至少一个启用的操作员"的检查，
    /// 本用例必红（又变回能停用）。
    /// </para>
    /// </remarks>
    [Fact]
    public void 停用最后一个可用操作员会被拒绝()
    {
        using var services = _host.CreateServicesForTest();

        var ex = Assert.Throws<DomainValidationException>(() =>
            services.Config.Mutate(document => document with
            {
                Operators = [.. document.Operators.Select(o => o with { IsEnabled = false })]
            }));

        Assert.Contains("没有一个启用的操作员", ex.Message, StringComparison.Ordinal);

        // 原有配置没被改坏：还能正常登录
        var op = services.Session.SignIn();
        Assert.True(op.Id > 0);
    }

    /// <summary>
    /// 免口令时可以切到另一个操作员（审计 A14）。
    /// </summary>
    /// <remarks>
    /// 隐含操作员恒取"第一个启用的人"，两个店员轮班时单据经手人全同 ——
    /// 退菜、作废、抹零事后查不出是谁做的。这条给了免口令场景下一个换人的入口。
    /// </remarks>
    [Fact]
    public void 免口令时可以切到另一个操作员()
    {
        using var services = _host.CreateServicesForTest();

        var first = services.Session.SignIn();
        var second = services.SettingsAdmin.AddOperator("晚班小李", YuPos.Domain.Entities.OperatorRole.Cashier);

        var switched = services.Session.SignInAs(second.Id);

        Assert.Equal(second.Id, switched.Id);
        Assert.Equal(second.Id, services.Session.RequireOperatorId());
        Assert.NotEqual(first.Id, services.Session.RequireOperatorId());
    }

    /// <summary>设了口令时不许绕过登录页换人。</summary>
    [Fact]
    public void 设了口令时不能直接切操作员()
    {
        using var services = _host.CreateServicesForTest();

        services.Session.SignIn();
        var second = services.SettingsAdmin.AddOperator("晚班小李", YuPos.Domain.Entities.OperatorRole.Cashier);

        SetPassword(services, "1234");

        var ex = Assert.Throws<DomainValidationException>(() => services.Session.SignInAs(second.Id));

        Assert.Contains("登录页", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>停用的人不能被切成当前操作员。</summary>
    [Fact]
    public void 停用的操作员不能切换过去()
    {
        using var services = _host.CreateServicesForTest();

        services.Session.SignIn();
        var second = services.SettingsAdmin.AddOperator("晚班小李", YuPos.Domain.Entities.OperatorRole.Cashier);
        services.SettingsAdmin.SetEnabled(second.Id, false);

        Assert.Throws<DomainValidationException>(() => services.Session.SignInAs(second.Id));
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

    /// <summary>
    /// **免口令时反复 Reset 不会重复登录** —— 这条守的是一次真实崩溃。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用户报"点切换操作员，再点进入，软件就崩了"。根因是无限递归：
    /// </para>
    /// <code>
    /// 点进入 → SignIn → SignedIn 事件 → 外层处理里调 Reset()
    ///        → 免口令自动再 SignIn → SignedIn 事件 → 又 Reset() → ……
    /// </code>
    /// <para>
    /// 栈溢出，进程直接没。所以 <c>Reset()</c> 里加了"已登录就不再自动进"的判断，
    /// 这条测试把它钉住：连续 Reset 三次只应当产生一次登录。
    /// </para>
    /// </remarks>
    [Fact]
    public void 免口令时反复重置登录页只登录一次()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();

            // 构造 LoginPage 时就会免口令放行（Attach → Reset）
            var page = new YuPos.App.Views.LoginPage(services);
            Assert.True(services.Session.IsSignedIn);

            var signedInCount = 0;
            page.SignedIn += () => signedInCount++;

            // 已登录状态下再重置三次：一次都不该再触发登录。
            // 老代码（无条件自动 SignIn）这里会是 3 —— 也就是那条导致栈溢出的递归路径。
            page.Reset();
            page.Reset();
            page.Reset();

            Assert.Equal(0, signedInCount);
            Assert.True(services.Session.IsSignedIn);

            // 登出之后再重置，才会重新放行一次 —— 这是"重新进入"的正常路径
            services.Session.SignOut();
            page.Reset();

            Assert.Equal(1, signedInCount);
            Assert.True(services.Session.IsSignedIn);
        });
    }

    /// <summary>设了口令时 Reset 不会自动放行，必须真输口令。</summary>
    [Fact]
    public void 设了口令时重置不会自动放行()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _host.CreateServicesForTest();
            SetPassword(services, "1234");

            var page = new YuPos.App.Views.LoginPage(services);

            var signedIn = 0;
            page.SignedIn += () => signedIn++;

            page.Reset();

            Assert.Equal(0, signedIn);
            Assert.False(services.Session.IsSignedIn);
        });
    }
}

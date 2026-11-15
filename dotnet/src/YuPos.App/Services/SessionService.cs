using YuPos.Data.Files;
using YuPos.Data.Security;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.App.Services;

/// <summary>
/// 登录会话。
///
/// <para>
/// <b>2026-11-01 改版</b>：原来是"选一个操作员 + 输他的口令"，
/// 现在改成<b>一个店铺口令</b>（用户要求"不需要设置操作员，登录逻辑改为密码登录"）。
/// 收银台上通常就一台机器、一两个人，列一排人再输口令是多余的一步。
/// </para>
///
/// <para>
/// 口令存在配置文件里（<c>AppSettings.App.LoginPasswordHash</c>，scrypt 哈希）。
/// <b>没设口令时直接放行</b> —— 单人小店开机就该直接进，
/// 不该被一个从没设过的口令挡在门外。
/// </para>
///
/// <para>
/// 订单仍然要记"谁开单"，所以内部保留一个<b>隐含操作员</b>：
/// 数据库里第一个启用的操作员（初始数据会建一个"收银员"）。
/// 界面上不再让人选，但单据上的经手人不是空的。
/// </para>
/// </summary>
public sealed class SessionService
{
    private readonly AppConfigStore _config;
    private readonly AppSettings _settings;

    public SessionService(AppConfigStore config, AppSettings settings)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>当前会话对应的操作员（单据经手人用）；未登录为 null</summary>
    public Operator? Current { get; private set; }

    public bool IsSignedIn => Current is not null;

    /// <summary>会话变化（登录/登出）时触发，界面据此刷新顶栏与登录门</summary>
    public event Action? Changed;

    /// <summary>是否设了登录口令（没设就是"开机直接进"）</summary>
    public bool HasPassword => PasswordHasher.HasPassword(_settings.App.LoginPasswordHash);

    /// <summary>
    /// 登录。
    /// </summary>
    /// <param name="password">店铺口令；<see cref="HasPassword"/> 为 false 时忽略</param>
    /// <exception cref="DomainValidationException">口令不对，或库里一个可用的操作员都没有</exception>
    public Operator SignIn(string? password = null)
    {
        if (HasPassword && !PasswordHasher.Verify(password, _settings.App.LoginPasswordHash))
        {
            // 不区分"没输"与"输错"：少给攻击者一点信息
            throw new DomainValidationException("口令不正确");
        }

        // 隐含操作员：第一个启用的人。没有就报错而不是造假数据 ——
        // 订单要记经手人，凭空造一个会让对账时查不出这是谁。
        Current = ImplicitOperator() ?? throw new DomainValidationException(
            "没有可用的操作员，请重新初始化数据（删除数据库文件后重启）");

        Changed?.Invoke();
        return Current;
    }

    public void SignOut()
    {
        Current = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// 直接切到某个操作员（免口令时用）。
    /// </summary>
    /// <param name="operatorId">操作员 id</param>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它</b>：免口令时 <see cref="ImplicitOperator"/> 恒取"第一个启用的人"，
    /// 于是两个店员轮班时，早班与晚班的单子经手人完全相同，而且与真实点击人无关 ——
    /// 退菜、作废、抹零这些"改已经发生的事"事后查不出是谁做的。
    /// </para>
    /// <para>
    /// <b>设了店铺口令时不允许绕过</b>：那时候换人应当从登录页重新进。
    /// </para>
    /// </remarks>
    public Operator SignInAs(long operatorId)
    {
        if (HasPassword)
        {
            throw new DomainValidationException("已设置店铺口令，切换操作员请从登录页重新进入");
        }

        var row = _config.Operators.FirstOrDefault(o => o.Id == operatorId && o.IsEnabled)
            ?? throw new DomainValidationException($"操作员 {operatorId} 不存在，或已被停用");

        Current = AppConfigFile.ToEntity(row);
        Changed?.Invoke();
        return Current;
    }

    /// <summary>顶栏显示的名字</summary>
    public string DisplayName => Current?.Name ?? "未登录";

    /// <summary>取当前操作员 id（开单、退菜等要记经手人时用）</summary>
    public long RequireOperatorId() =>
        Current?.Id ?? throw new DomainValidationException("请先登录");

    /// <summary>
    /// 隐含操作员：配置文件里第一个启用的人。
    /// </summary>
    /// <remarks>
    /// 界面上不再让人选操作员，但单据必须有经手人 ——
    /// 所以固定用第一个。默认配置会带一个「收银员」，正常情况下不会为空。
    /// </remarks>
    public Operator? ImplicitOperator() =>
        _config.Operators
            .Where(o => o.IsEnabled)
            .OrderBy(o => o.Id)
            .Select(AppConfigFile.ToEntity)
            .FirstOrDefault();
}

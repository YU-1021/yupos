using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Data.Repositories;
using YuPos.Data.Security;

namespace YuPos.App.Services;

/// <summary>
/// 会话：当前登录的操作员。
///
/// <para>
/// 登录的意义不只是"鉴权"：单据要记经手人（<c>order.operator_id</c>、<c>confirmed_by</c>），
/// 出了差错要能追到人。所以没登录就不该开单。
/// </para>
///
/// <para>
/// 口令校验走 <see cref="PasswordHasher"/>，与旧版共用同一批 <c>scrypt$salt$hash</c>。
/// <b>没有设口令的操作员可一键登录</b> —— 单店常见，也符合旧版行为；
/// 设了口令的必须输对。
/// </para>
/// </summary>
public sealed class SessionService
{
    private readonly Repositories _repositories;

    public SessionService(Repositories repositories)
    {
        _repositories = repositories ?? throw new ArgumentNullException(nameof(repositories));
    }

    /// <summary>当前操作员；未登录为 null</summary>
    public Operator? Current { get; private set; }

    public bool IsSignedIn => Current is not null;

    /// <summary>会话变化（登录/登出）时触发，界面据此刷新顶栏</summary>
    public event Action? Changed;

    /// <summary>可登录的操作员（只列启用的）</summary>
    public IReadOnlyList<Operator> AvailableOperators() =>
        _repositories.Operators.All()
            .Where(o => o.IsEnabled)
            .OrderBy(o => o.Id)
            .ToArray();

    /// <summary>
    /// 登录。
    /// </summary>
    /// <param name="operatorId">操作员 id</param>
    /// <param name="password">口令；该操作员没设口令时可为空</param>
    /// <exception cref="DomainValidationException">操作员不存在/已停用，或口令不对</exception>
    public Operator SignIn(long operatorId, string? password = null)
    {
        var op = _repositories.Operators.GetByKey(operatorId)
            ?? throw new DomainValidationException("操作员不存在");

        if (!op.IsEnabled)
        {
            throw new DomainValidationException($"操作员「{op.Name}」已停用");
        }

        if (PasswordHasher.HasPassword(op.PwdHash))
        {
            if (!PasswordHasher.Verify(password, op.PwdHash))
            {
                // 不区分"没输"与"输错"：少给攻击者一点信息
                throw new DomainValidationException("口令不正确");
            }
        }

        Current = op;
        Changed?.Invoke();
        return op;
    }

    public void SignOut()
    {
        Current = null;
        Changed?.Invoke();
    }

    /// <summary>顶栏显示的操作员名</summary>
    public string DisplayName => Current?.Name ?? "未登录";

    /// <summary>当前操作员 id（开单时记经手人）；未登录抛异常</summary>
    public long RequireOperatorId() =>
        Current?.Id ?? throw new DomainValidationException("请先登录操作员");
}

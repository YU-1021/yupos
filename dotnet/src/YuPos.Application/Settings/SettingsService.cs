using YuPos.Data.Repositories;
using YuPos.Data.Security;
using YuPos.Data.Settings;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Settings;

/// <summary>
/// 系统设置：配置文件与操作员。
///
/// <para>
/// 配置存在 <c>%APPDATA%\yupos\app.config.json</c>（与旧版同一个文件），
/// 保存时<b>合并</b>而不是整份覆盖 —— 别的程序写进去的键不该被我们抹掉。
/// </para>
///
/// <para><b>操作员的两条守卫</b>（都是"防呆"，防的是把自己锁在门外）：</para>
/// <list type="number">
///   <item><b>不能停用/删除最后一个启用的操作员</b> —— 否则登录页一个人都列不出来，
///     程序就进不去了；</item>
///   <item><b>被订单引用过的操作员不能删</b>（开单人、经手人），
///     只能停用 —— 删了历史单据的"谁经手的"就断了。</item>
/// </list>
/// </summary>
public sealed class SettingsService
{
    private readonly Repositories _repos;

    public SettingsService(Repositories repositories) =>
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));

    // ─────────────────────────── 配置 ───────────────────────────

    /// <summary>当前配置（不存在则给默认值）</summary>
    public static AppSettings Load(Action<string>? warn = null) => SettingsStore.Load(warn: warn);

    /// <summary>保存配置（合并写入，保留别的程序写的未知键）</summary>
    public static void Save(AppSettings settings) => SettingsStore.Save(settings);

    /// <summary>配置文件路径（界面上给个提示，方便备份）</summary>
    public static string ConfigFile => SettingsStore.ConfigFile;

    // ─────────────────────────── 操作员 ───────────────────────────

    /// <summary>全部操作员</summary>
    public IReadOnlyList<Operator> Operators() =>
        [.. _repos.Operators.All().OrderBy(o => o.Id)];

    /// <summary>新增操作员</summary>
    /// <param name="name">姓名（唯一）</param>
    /// <param name="role">角色：cashier / manager</param>
    /// <param name="password">口令；留空表示免口令（单人小店常用）</param>
    public Operator AddOperator(string name, string role, string? password = null)
    {
        var trimmed = RequireName(name);
        RequireRole(role);
        RequireNameFree(trimmed, excludeId: null);

        var op = new Operator
        {
            Name = trimmed,
            Role = role,
            PwdHash = PasswordHasher.Hash(password),
            IsEnabled = true,
            CreatedAt = AppTime.ToDbText(DateTime.Now)
        };

        op.Id = _repos.Operators.Insert(op);
        return op;
    }

    public void RenameOperator(long operatorId, string name)
    {
        var op = Require(operatorId);
        var trimmed = RequireName(name);
        RequireNameFree(trimmed, excludeId: operatorId);

        op.Name = trimmed;
        op.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Operators.Update(op, operatorId);
    }

    /// <summary>设置口令。<paramref name="password"/> 留空表示改成免口令。</summary>
    public void SetPassword(long operatorId, string? password)
    {
        var op = Require(operatorId);
        op.PwdHash = PasswordHasher.Hash(password);
        op.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Operators.Update(op, operatorId);
    }

    public void SetRole(long operatorId, string role)
    {
        var op = Require(operatorId);
        RequireRole(role);

        op.Role = role;
        op.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Operators.Update(op, operatorId);
    }

    /// <summary>
    /// 停用 / 启用。
    /// </summary>
    /// <remarks>
    /// <b>不能停用最后一个启用的操作员</b>：停掉之后就没人能登录了，
    /// 而且界面上没有任何入口能恢复（登录页列不出人）。
    /// </remarks>
    public void SetEnabled(long operatorId, bool enabled)
    {
        var op = Require(operatorId);

        if (!enabled && IsLastEnabled(op))
        {
            throw new DomainStateException(
                $"「{op.Name}」是最后一个启用的操作员，停用后就没人能登录了；请先新增一个");
        }

        op.IsEnabled = enabled;
        op.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Operators.Update(op, operatorId);
    }

    /// <summary>
    /// 删除操作员。
    /// </summary>
    /// <remarks>
    /// 开过单的人不能删：订单上的开单人/经手人是外键，删了历史单据的
    /// "谁经手的"就断了。这种情况请改成停用。
    /// </remarks>
    public void DeleteOperator(long operatorId)
    {
        var op = Require(operatorId);

        if (IsLastEnabled(op))
        {
            throw new DomainStateException(
                $"「{op.Name}」是最后一个启用的操作员，删除后就没人能登录了");
        }

        var used = _repos.Orders.All().Count(o => o.OperatorId == operatorId || o.ConfirmedBy == operatorId);
        if (used > 0)
        {
            throw new DomainStateException(
                $"「{op.Name}」经手过 {used} 张单，不能删除；请改成停用");
        }

        _repos.Operators.Delete(operatorId);
    }

    // ─────────────────────────── 校验 ───────────────────────────

    private static string RequireName(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("姓名不能为空");
        }

        return trimmed.Length > 12
            ? throw new DomainValidationException("姓名过长（最多 12 个字）")
            : trimmed;
    }

    private static void RequireRole(string role)
    {
        if (!string.Equals(role, OperatorRole.Cashier, StringComparison.Ordinal) &&
            !string.Equals(role, OperatorRole.Manager, StringComparison.Ordinal))
        {
            throw new DomainValidationException("角色只能是「收银员」或「店长」");
        }
    }

    private void RequireNameFree(string name, long? excludeId)
    {
        var clash = _repos.Operators.All().Any(o =>
            (excludeId is null || o.Id != excludeId)
            && string.Equals(o.Name, name, StringComparison.Ordinal));

        if (clash)
        {
            throw new DomainValidationException($"已经有叫「{name}」的操作员了");
        }
    }

    private Operator Require(long operatorId) =>
        _repos.Operators.GetByKey(operatorId) ?? throw new DomainNotFoundException("操作员不存在");

    /// <summary>是不是"唯一还启用的那个"（停用/删除前必须拦）</summary>
    private bool IsLastEnabled(Operator op) =>
        op.IsEnabled && _repos.Operators.All().Count(o => o.IsEnabled) <= 1;

    /// <summary>角色中文名（界面与日志共用）</summary>
    public static string RoleText(string role) =>
        string.Equals(role, OperatorRole.Manager, StringComparison.Ordinal) ? "店长" : "收银员";
}

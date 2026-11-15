using YuPos.Data.Files;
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
/// 店铺设置存在老配置文件（<c>app.config.json</c>，与旧版同一个文件），
/// 保存时<b>合并</b>而不是整份覆盖 —— 别的程序写进去的键不该被我们抹掉。
/// 这一步将来会并进 <c>app-config.json</c> 的 settings 段。
/// </para>
///
/// <para>
/// <b>操作员在 <c>app-config.json</c> 里</b>（与桌台、打印机同一个文件）：
/// 人不多、改得更少，没必要占数据库的表；数据库只放订单。
/// 口令哈希（scrypt）跟着进文件 —— 不带的话，导入一次配置就把登录弄丢了。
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
    private readonly AppConfigStore _config;

    public SettingsService(Repositories repositories, AppConfigStore config)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    // ─────────────────────────── 配置 ───────────────────────────

    /// <summary>当前配置（不存在则给默认值）</summary>
    public static AppSettings Load(Action<string>? warn = null) => SettingsStore.Load(warn: warn);

    /// <summary>保存配置（合并写入，保留别的程序写的未知键）</summary>
    public static void Save(AppSettings settings) => SettingsStore.Save(settings);

    /// <summary>配置文件路径（界面上给个提示，方便备份）</summary>
    public static string ConfigFile => SettingsStore.ConfigFile;

    /// <summary>配置文件路径（<c>app-config.json</c>，与菜单同一个目录）</summary>
    public string SettingsFile => _config.Path;

    /// <summary>
    /// 把设置写进 <c>app-config.json</c> 的 settings 段（桌台/操作员/打印机段原样保留）。
    /// </summary>
    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        SettingsStore.SaveTo(_config.ConfigDirectory, settings);
    }

    /// <summary>操作员所在的配置文件路径（<c>app-config.json</c>）</summary>
    public string OperatorsFile => _config.Path;

    /// <summary>重新从磁盘读配置（记事本改完用）</summary>
    public void Reload() => _config.ReloadFromDisk();

    /// <summary>导出成文本（写文件的事由界面做）</summary>
    public string ExportText() => AppConfigFile.Serialize(_config.Snapshot());

    /// <summary>
    /// 导入一份配置文本（覆盖式：桌台/操作员/打印机整份替换）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>先整份校验再落盘</b>：导入会一次换掉全部桌台、操作员与打印机 ——
    /// 写坏了店主连开台、登录都做不了。所以顺序是 解析校验 → 原子写（自动留 .bak）
    /// → 成功后内存才换新；解析失败时现有配置与磁盘文件一个字都不动。
    /// </para>
    /// <para>
    /// 口令哈希跟着导入（否则导完登录就丢）；历史订单里的 <c>operator_id</c> 是快照，
    /// 不受这次替换影响。
    /// </para>
    /// </remarks>
    /// <exception cref="DomainValidationException">内容不合法（会说明是哪条不对）</exception>
    public void Import(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        _config.Replace(AppConfigFile.Parse(json));
    }

    // ─────────────────────────── 操作员 ───────────────────────────

    /// <summary>全部操作员</summary>
    public IReadOnlyList<Operator> Operators() =>
        [.. _config.Operators.OrderBy(o => o.Id).Select(AppConfigFile.ToEntity)];

    /// <summary>新增操作员</summary>
    /// <param name="name">姓名（唯一）</param>
    /// <param name="role">角色：cashier / manager</param>
    /// <param name="password">口令；留空表示免口令（单人小店常用）</param>
    public Operator AddOperator(string name, string role, string? password = null)
    {
        var trimmed = RequireName(name);
        RequireRole(role);

        var row = new OperatorRow(
            _config.NextOperatorId(),
            trimmed,
            PasswordHasher.Hash(password),
            role,
            true);

        _config.Mutate(document =>
        {
            RequireNameFree(document, trimmed, excludeId: null);

            return document with { Operators = [.. document.Operators, row] };
        });

        return AppConfigFile.ToEntity(row);
    }

    public void RenameOperator(long operatorId, string name)
    {
        var trimmed = RequireName(name);

        _config.Mutate(document =>
        {
            var op = Require(document, operatorId);

            RequireNameFree(document, trimmed, excludeId: operatorId);

            return document with
            {
                Operators = Replace(document.Operators, op with { Name = trimmed })
            };
        });
    }

    /// <summary>设置口令。<paramref name="password"/> 留空表示改成免口令。</summary>
    public void SetPassword(long operatorId, string? password) =>
        _config.Mutate(document =>
        {
            var op = Require(document, operatorId);

            return document with
            {
                Operators = Replace(document.Operators, op with { PwdHash = PasswordHasher.Hash(password) })
            };
        });

    public void SetRole(long operatorId, string role)
    {
        RequireRole(role);

        _config.Mutate(document =>
        {
            var op = Require(document, operatorId);

            return document with
            {
                Operators = Replace(document.Operators, op with { Role = role })
            };
        });
    }

    /// <summary>
    /// 停用 / 启用。
    /// </summary>
    /// <remarks>
    /// <b>不能停用最后一个启用的操作员</b>：停掉之后就没人能登录了，
    /// 而且界面上没有任何入口能恢复（登录页列不出人）。
    /// </remarks>
    public void SetEnabled(long operatorId, bool enabled) =>
        _config.Mutate(document =>
        {
            var op = Require(document, operatorId);

            if (!enabled && IsLastEnabled(document, op))
            {
                throw new DomainStateException(
                    $"「{op.Name}」是最后一个启用的操作员，停用后就没人能登录了；请先新增一个");
            }

            return document with
            {
                Operators = Replace(document.Operators, op with { IsEnabled = enabled })
            };
        });

    /// <summary>
    /// 删除操作员。
    /// </summary>
    /// <remarks>
    /// 开过单的人不能删：订单上的开单人/经手人是<b>快照</b>（v3 起不再有外键），
    /// 但删了之后"这单是谁开的"就查不到人了。这种情况请改成停用。
    /// </remarks>
    public void DeleteOperator(long operatorId)
    {
        var row = _config.Operators.FirstOrDefault(o => o.Id == operatorId)
            ?? throw new DomainNotFoundException("操作员不存在");

        if (row.IsEnabled && _config.Operators.Count(o => o.IsEnabled) <= 1)
        {
            throw new DomainStateException(
                $"「{row.Name}」是最后一个启用的操作员，删除后就没人能登录了");
        }

        var used = _repos.Orders.All().Count(o => o.OperatorId == operatorId || o.ConfirmedBy == operatorId);
        if (used > 0)
        {
            throw new DomainStateException(
                $"「{row.Name}」经手过 {used} 张单，不能删除；请改成停用");
        }

        _config.Mutate(document => document with
        {
            Operators = [.. document.Operators.Where(o => o.Id != operatorId)]
        });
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

    private static void RequireNameFree(AppConfigDocument document, string name, long? excludeId)
    {
        var clash = document.Operators.Any(o =>
            (excludeId is null || o.Id != excludeId)
            && string.Equals(o.Name, name, StringComparison.Ordinal));

        if (clash)
        {
            throw new DomainValidationException($"已经有叫「{name}」的操作员了");
        }
    }

    private static OperatorRow Require(AppConfigDocument document, long operatorId) =>
        document.Operators.FirstOrDefault(o => o.Id == operatorId)
        ?? throw new DomainNotFoundException("操作员不存在");

    /// <summary>是不是"唯一还启用的那个"（停用/删除前必须拦）</summary>
    private static bool IsLastEnabled(AppConfigDocument document, OperatorRow op) =>
        op.IsEnabled && document.Operators.Count(o => o.IsEnabled) <= 1;

    private static IReadOnlyList<OperatorRow> Replace(IReadOnlyList<OperatorRow> rows, OperatorRow updated) =>
        [.. rows.Select(o => o.Id == updated.Id ? updated : o)];

    /// <summary>角色中文名（界面与日志共用）</summary>
    public static string RoleText(string role) =>
        string.Equals(role, OperatorRole.Manager, StringComparison.Ordinal) ? "店长" : "收银员";
}

namespace YuPos.Domain.Entities;

/// <summary>操作员角色。</summary>
public static class OperatorRole
{
    public const string Cashier = "cashier";

    /// <summary>店长/老板：可作废订单、改设置</summary>
    public const string Manager = "manager";
}

/// <summary>
/// 操作员。对应表 <c>operator</c>。
/// </summary>
/// <remarks>
/// 所有收款、改单、作废动作都要记录操作员，这是对账与追责的基础。
/// 口令以 scrypt + 随机盐保存，<see cref="PwdHash"/> 里不含明文。
/// </remarks>
public sealed class Operator
{
    public long Id { get; set; }

    /// <summary>显示名，唯一</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>口令哈希（scrypt + 盐）。可为空表示未设置口令</summary>
    public string? PwdHash { get; set; }

    /// <summary>角色，见 <see cref="OperatorRole"/></summary>
    public string Role { get; set; } = OperatorRole.Cashier;

    public bool IsEnabled { get; set; } = true;

    public string? LastLoginAt { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string? UpdatedAt { get; set; }
}

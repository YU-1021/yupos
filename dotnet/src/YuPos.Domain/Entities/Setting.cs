namespace YuPos.Domain.Entities;

/// <summary>
/// 键值设置。对应表 <c>setting</c>。
/// </summary>
/// <remarks>
/// 存的是"用户改过的项"（覆盖默认配置），不是全量配置。
/// 键名与旧版一致（如 <c>app.shopName</c>、<c>receipt.title</c>），
/// 因为旧版程序还要读同一个库。
/// </remarks>
public sealed class Setting
{
    public string Key { get; set; } = string.Empty;

    /// <summary>值统一按字符串存；读取方负责解析（bool / 数字 / 文本）</summary>
    public string? Value { get; set; }

    public string? UpdatedAt { get; set; }
}

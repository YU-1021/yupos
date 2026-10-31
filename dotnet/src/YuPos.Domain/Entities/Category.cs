namespace YuPos.Domain.Entities;

/// <summary>
/// 菜品分类。对应表 <c>category</c>。
/// </summary>
/// <remarks>
/// 属性名与数据库列名的对应关系由 <c>YuPos.Data.Sqlite.ColumnConvention</c> 约定：
/// PascalCase ↔ snake_case（<see cref="SortNo"/> ↔ <c>sort_no</c>）。
/// 两侧的完整性由 <c>EntityColumnCoverageTests</c> 机器校验，改一边漏另一边会直接测试失败。
/// </remarks>
public sealed class Category
{
    public long Id { get; set; }

    /// <summary>分类名，全局唯一</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>排序号，小的在前（决定菜单与出菜单里分类的先后）</summary>
    public long SortNo { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>创建时间，本地时间 <c>yyyy-MM-dd HH:mm:ss</c></summary>
    public string CreatedAt { get; set; } = string.Empty;

    public string? UpdatedAt { get; set; }
}

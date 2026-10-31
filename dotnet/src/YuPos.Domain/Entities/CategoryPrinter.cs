namespace YuPos.Domain.Entities;

/// <summary>
/// 分类 → 厨房打印机 的兜底映射。对应表 <c>category_printer</c>。
/// </summary>
/// <remarks>
/// 一个分类可以映射多台打印机（实现"一菜多打"：同一道菜既出热菜口又出打荷口）。
/// 这是复合主键表，没有自增 id。
/// </remarks>
public sealed class CategoryPrinter
{
    public long CategoryId { get; set; }

    public long PrinterId { get; set; }
}

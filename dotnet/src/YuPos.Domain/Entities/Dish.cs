namespace YuPos.Domain.Entities;

/// <summary>
/// 菜品。对应表 <c>dish</c>。
/// </summary>
public sealed class Dish
{
    public long Id { get; set; }

    public long CategoryId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>助记码 / 条码，供扫码枪直接查菜（扫码枪是键盘设备，输入的就是这个码）</summary>
    public string? Code { get; set; }

    /// <summary>售价，单位「分」。永远不用浮点，对齐微信 <c>total_fee</c></summary>
    public long PriceCent { get; set; }

    /// <summary>单位，默认「份」</summary>
    public string Unit { get; set; } = "份";

    /// <summary>
    /// 是否参与厨房打印。设为 false 的是酒水、预包装食品这类不需要后厨做的。
    /// 注意：这个开关**只管送不送厨房**，出菜单/加菜单仍会列出（服务员一样要上）。
    /// </summary>
    public bool PrintKitchen { get; set; } = true;

    /// <summary>指定厨房打印机；为空时按分类映射兜底</summary>
    public long? KitchenPrinterId { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>同一分类内的排序号</summary>
    public long SortNo { get; set; }

    public string? Remark { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string? UpdatedAt { get; set; }
}

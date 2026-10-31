namespace YuPos.Domain.Entities;

/// <summary>
/// 桌台区域。
/// </summary>
/// <remarks>
/// 用常量而不是枚举：区域名可以由店主自己加（"大厅""房间"只是内置的两个起点，
/// 还可以有"二楼""包间1"之类）。存的是文本，比较与显示都直接用它。
/// </remarks>
public static class TableArea
{
    public const string Hall = "大厅";
    public const string Room = "房间";

    /// <summary>内置区域，用于首次初始化与界面下拉的默认项</summary>
    public static readonly IReadOnlyList<string> BuiltIn = [Hall, Room];
}

/// <summary>
/// 桌台。对应表 <c>dining_table</c>。
///
/// <para>
/// 点单主页的桌台图按它渲染：一个区域的桌台铺成一片，
/// 空闲显示绿色、有未结账单显示红色。
/// </para>
///
/// <para>
/// <b>为什么订单用"桌名"而不是"桌台 id"关联</b>：
/// 桌名是店主与客人都看得懂的东西，历史单据、小票、对账都直接显示它；
/// 用 id 就得在每处再查一次名字，而且桌台被删掉后历史单据会失去可读性。
/// 代价是改名后旧单仍显示旧名 —— 这恰恰是我们要的（单据要反映当时的事实）。
/// </para>
/// </summary>
public sealed class DiningTable
{
    public long Id { get; set; }

    /// <summary>桌名（唯一）。同时是订单里的 <c>table_no</c></summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>所属区域（大厅 / 房间 / …）</summary>
    public string Area { get; set; } = TableArea.Hall;

    /// <summary>同区域内的展示顺序</summary>
    public long SortNo { get; set; }

    /// <summary>停用的桌台不出现在桌台图上</summary>
    public bool IsEnabled { get; set; } = true;

    public string CreatedAt { get; set; } = string.Empty;

    public string? UpdatedAt { get; set; }
}

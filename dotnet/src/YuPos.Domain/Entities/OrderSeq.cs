namespace YuPos.Domain.Entities;

/// <summary>
/// 单号流水：按营业日统计已用序号。对应表 <c>order_seq</c>。
/// </summary>
/// <remarks>
/// 单号形如 <c>Y20261031-0007</c>。序号按日期独立计数（跨日重新从 1 开始）。
/// 用独立的表 + 主键冲突重试来保证并发下不重号，而不是"查最大值 + 1"。
/// </remarks>
public sealed class OrderSeq
{
    /// <summary>营业日，<c>yyyyMMdd</c></summary>
    public string BizDate { get; set; } = string.Empty;

    /// <summary>该日已用的最大序号</summary>
    public long Seq { get; set; }
}

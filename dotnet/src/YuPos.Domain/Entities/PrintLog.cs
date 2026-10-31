namespace YuPos.Domain.Entities;

/// <summary>
/// 打印投递日志。对应表 <c>print_log</c>。
/// </summary>
/// <remarks>
/// 与 <see cref="PrintTicket"/> 的区别：工单记录"这张单包含哪些菜、归属哪台机器"，
/// 日志记录"这一次投递成功没有、耗时多少"。一次工单可能对应多次投递（失败重试、补打）。
/// </remarks>
public sealed class PrintLog
{
    public long Id { get; set; }

    public long OrderId { get; set; }

    /// <summary>任务类型：receipt 顾客小票 / kitchen 厨房单 / slip_order 出菜单 / slip_add 加菜单</summary>
    public string JobType { get; set; } = string.Empty;

    public long? PrinterId { get; set; }

    public string? PrinterName { get; set; }

    public long? PaperCols { get; set; }

    public long? ItemCount { get; set; }

    /// <summary>SUCCESS / FAIL</summary>
    public string Status { get; set; } = string.Empty;

    public string? ErrMsg { get; set; }

    public long? OperatorId { get; set; }

    public string CreatedAt { get; set; } = string.Empty;
}

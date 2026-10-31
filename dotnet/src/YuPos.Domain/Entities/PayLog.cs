namespace YuPos.Domain.Entities;

/// <summary>
/// 微信接口请求/响应留痕。对应表 <c>pay_log</c>。
/// </summary>
/// <remarks>
/// <para>
/// 这张表存**完整 XML**，是 45 秒超时争议与对账时的唯一证据，所以不能省。
/// 但它也是全库增长最快的表：轮询期间每笔付款会产生 1 次请求 + 约 15 次查询，
/// 每行 3KB 上下 —— 100 单/天约 5.6MB/天（≈2GB/年）。
/// </para>
/// <para>
/// <b>待办（P8/P2 阶段）</b>：加保留策略 —— 90 天内全量，更早的只保留摘要字段、
/// 把 <see cref="RequestXml"/> 与 <see cref="ResponseXml"/> 置空。
/// </para>
/// </remarks>
public sealed class PayLog
{
    public long Id { get; set; }

    public long? TransactionId { get; set; }

    public string? OutTradeNo { get; set; }

    /// <summary>接口名：micropay / orderquery / reverse（unifiedorder 已停用）</summary>
    public string Api { get; set; } = string.Empty;

    public string? RequestXml { get; set; }

    public string? ResponseXml { get; set; }

    public long? HttpStatus { get; set; }

    /// <summary>本次调用耗时（毫秒）</summary>
    public long? CostMs { get; set; }

    /// <summary>是否成功。可为空表示未判定</summary>
    public bool? Ok { get; set; }

    public string? ErrCode { get; set; }

    public string CreatedAt { get; set; } = string.Empty;
}

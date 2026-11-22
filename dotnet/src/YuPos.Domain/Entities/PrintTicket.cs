namespace YuPos.Domain.Entities;

/// <summary>工单打印来源。</summary>
/// <remarks>
/// 类名用 <c>TicketPrintMode</c> 而非 <c>PrintMode</c>：后者与
/// <see cref="PrintTicket.PrintMode"/> 属性同名会造成引用歧义。
/// </remarks>
public static class TicketPrintMode
{
    /// <summary>开单/加菜/退菜时自动出单</summary>
    public const string Auto = "AUTO";

    /// <summary>收银员点「打加菜单 / 打退菜单」手动出单</summary>
    public const string Manual = "MANUAL";

    /// <summary>对已有工单的补打（只记日志，不改归属）</summary>
    public const string Reprint = "REPRINT";
}

/// <summary>
/// 工单状态。对应 <c>print_ticket.status</c>。
/// </summary>
/// <remarks>
/// <para>
/// 原先这几个值是 <c>PrintService</c> 里的私有常量，打印队列页要做筛选/汇总时
/// 只能硬编码字符串 —— 拼错一个字母就是"筛不出东西"，而且编译不报错。
/// 提到 Domain 层公开，界面与服务共用同一份定义。
/// </para>
/// <para>
/// <b>为什么要有 <see cref="Voided"/></b>：失败的单有两种结局 ——
/// 补打成功（变 SUCCESS），或者店家决定"这张不打了"（纸已经被厨房手写单替代等）。
/// 后者必须留痕但不再出现在待办里，所以是独立状态，<b>不是删除记录</b>。
/// </para>
/// </remarks>
public static class TicketStatus
{
    /// <summary>已生成、还没出结果</summary>
    public const string Pending = "PENDING";

    /// <summary>已成功送出打印机</summary>
    public const string Success = "SUCCESS";

    /// <summary>
    /// 已提交给打印后台，但**没能确认纸出来了**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这一档是 2026-11-15 加的真话档。原来只有"成功/失败"：
    /// 而 <c>WritePrinter</c> 成功只是"后台收下了字节"，纸可能根本没出来
    /// （打印机没开机、勾了脱机使用、队列被暂停）。那种情况既不能报成功
    /// （否则没人去补打），也不该直接报失败（否则会白补一张马上要出来的单）。
    /// </para>
    /// <para>
    /// 它<b>进"待补打"列表</b>：人看一眼厨房，没纸就补打 —— 这正是要人做的事。
    /// </para>
    /// </remarks>
    public const string Unconfirmed = "UNCONFIRMED";

    /// <summary>打印失败（打印机离线、纸卡住等），等人工补打</summary>
    public const string Fail = "FAIL";

    /// <summary>人工标记"不再打"（保留记录，不再出现在待办）</summary>
    public const string Voided = "VOIDED";
}

/// <summary>
/// 厨房工单。对应表 <c>print_ticket</c>。
/// </summary>
/// <remarks>
/// <para>
/// 为什么要独立的工单表：早期只有"某行是否打印过"的布尔标记，导致补打做不对 ——
/// 既分不清"哪张单包含哪些菜"，也分不清"某台打印机成没成功"。
/// 现在每生成一张单就落一行工单，<b>补打以工单为单位</b>，
/// 语义明确且完全不改动业务数据。
/// </para>
/// </remarks>
public sealed class PrintTicket
{
    public long Id { get; set; }

    public long OrderId { get; set; }

    /// <summary>工单号，唯一（补打时用于定位）</summary>
    public string TicketNo { get; set; } = string.Empty;

    /// <summary>工单类型：NORMAL 首单 / ADD 加菜单 / VOID 退菜单，见 <see cref="ItemChangeType"/></summary>
    public string TicketType { get; set; } = string.Empty;

    public long? PrinterId { get; set; }

    public string? PrinterName { get; set; }

    public long? PaperCols { get; set; }

    public long ItemCount { get; set; }

    /// <summary>菜品快照（JSON）。补打时直接用它重排，不再回头查业务表</summary>
    public string ItemsJson { get; set; } = "[]";

    /// <summary>文本快照。打印机不可用时供系统打印兜底</summary>
    public string? Content { get; set; }

    /// <summary>来源，见 <see cref="TicketPrintMode"/></summary>
    public string PrintMode { get; set; } = TicketPrintMode.Auto;

    /// <summary>见 <see cref="TicketStatus"/>（PENDING / SUCCESS / FAIL）</summary>
    public string Status { get; set; } = TicketStatus.Pending;

    public string? ErrMsg { get; set; }

    /// <summary>
    /// 打印后台的作业号（Windows spooler job id），逗号分隔。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>事后复核靠它</b>：打印机预热慢时投递只能得出"已提交未确认"，
    /// 过几秒凭这些作业号回 spooler 问一句"作业还在不在" ——
    /// 全都不在了就说明纸出来了，把工单改成已打印。没有它，那个"未确认"会永远挂着。
    /// </para>
    /// <para>
    /// <b>为什么是"多个"</b>：一张厨房工单对应好几道菜、每道菜一个独立打印任务
    /// （一张纸 = 一个任务），所以一张工单会拿到多个作业号。
    /// 模拟打印、或关掉送达确认时为空。
    /// </para>
    /// </remarks>
    public string? JobIds { get; set; }

    /// <summary>哪一次核对把状态改成了成功（可空）</summary>
    public string? VerifiedAt { get; set; }

    public long? OperatorId { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    /// <summary>
    /// 浅拷贝一份。
    /// </summary>
    /// <remarks>
    /// 内存仓库把它交给调用方时用：仓库的锁只保护列表结构，不保护实体字段，
    /// 直接交出活引用会让"改状态"与"正在遍历的快照"互相看见中间态。
    /// </remarks>
    public PrintTicket Clone() => (PrintTicket)MemberwiseClone();
}

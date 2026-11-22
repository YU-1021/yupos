using YuPos.Domain.Entities;

namespace YuPos.Data.Sqlite;

/// <summary>一张表的元信息：实体类型、表名、主键列。</summary>
/// <param name="EntityType">对应的实体类型</param>
/// <param name="Table">表名（SQL 保留字如 <c>order</c> 会由仓储自动加引号）</param>
/// <param name="KeyColumn">主键列名。复合主键表填第一个列并在仓储里用专用方法</param>
public sealed record TableSpec(Type EntityType, string Table, string KeyColumn);

/// <summary>
/// 全部表的登记处 —— <b>唯一的事实来源</b>。
///
/// <para>
/// 仓储用它建实例，<c>EntityColumnCoverageTests</c> 用它做"实体属性 ↔ 表列"的双向完整性校验。
/// 之所以集中登记而不是每个仓储各写一遍：漏登记一张表会在测试里直接暴露，而不是等到运行时才发现。
/// </para>
///
/// <para>
/// <b>2026-11-15（v3）：只剩 7 张与生意有关的表。</b>
/// 配置类数据全部搬出数据库 —— 菜单在 <c>menu.json</c>，
/// 桌台/操作员/打印机在 <c>app-config.json</c>。所以这里不再登记
/// <c>category</c> / <c>dish</c> / <c>category_printer</c> / <c>dining_table</c> /
/// <c>operator</c> / <c>printer</c> / <c>setting</c> 这 7 张（它们已被删除）。
/// </para>
/// </summary>
public static class Tables
{
    // ── 运行期的 7 张表 ──

    public static readonly TableSpec Order = new(typeof(Order), "order", "id");
    public static readonly TableSpec OrderItem = new(typeof(OrderItem), "order_item", "id");
    public static readonly TableSpec OrderSeq = new(typeof(OrderSeq), "order_seq", "biz_date");
    public static readonly TableSpec PayLog = new(typeof(PayLog), "pay_log", "id");
    public static readonly TableSpec PayTransaction = new(typeof(PayTransaction), "pay_transaction", "id");
    public static readonly TableSpec PrintLog = new(typeof(PrintLog), "print_log", "id");
    public static readonly TableSpec PrintTicket = new(typeof(PrintTicket), "print_ticket", "id");

    /// <summary>运行期的全部表（覆盖率校验按这份清单走）</summary>
    public static readonly IReadOnlyList<TableSpec> All =
    [
        Order,
        OrderItem,
        OrderSeq,
        PayLog,
        PayTransaction,
        PrintLog,
        PrintTicket
    ];

    // ── v2 及更早才有的 7 张配置表 ──
    //
    // v3 已经把它们的表删了（配置搬进 menu.json / app-config.json）。
    // 这里保留 TableSpec 只有<b>一个用途</b>：升级前把库里存量导成文件
    // （见 AppServices 的 ExportLegacyConfig，必须在迁移之前跑）。
    // **运行期不要再写它们** —— 表已经不存在了。

    public static readonly TableSpec Category = new(typeof(Category), "category", "id");
    public static readonly TableSpec CategoryPrinter = new(typeof(CategoryPrinter), "category_printer", "category_id");
    public static readonly TableSpec DiningTable = new(typeof(DiningTable), "dining_table", "id");
    public static readonly TableSpec Dish = new(typeof(Dish), "dish", "id");
    public static readonly TableSpec Operator = new(typeof(Operator), "operator", "id");
    public static readonly TableSpec Printer = new(typeof(Printer), "printer", "id");

    /// <summary>v2 及更早的配置表（只为升级前的导出而存在）</summary>
    /// <remarks>
    /// <b>没有 <c>setting</c></b>：v2 的键值设置从来没有被导出过 ——
    /// <see cref="YuPos.Data.Files.AppConfigFile.FromDatabase"/> 只搬桌台/操作员/打印机，
    /// 设置项一直由 <c>app.config.json</c> 承载。所以这里不放一个没人读的登记项，
    /// 免得以后有人以为"库里的 setting 表还有用"。
    /// </remarks>
    public static readonly IReadOnlyList<TableSpec> LegacyConfig =
    [
        Category,
        CategoryPrinter,
        DiningTable,
        Dish,
        Operator,
        Printer
    ];
}

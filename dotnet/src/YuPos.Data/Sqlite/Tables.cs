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
/// </summary>
public static class Tables
{
    public static readonly TableSpec Category = new(typeof(Category), "category", "id");
    public static readonly TableSpec CategoryPrinter = new(typeof(CategoryPrinter), "category_printer", "category_id");
    public static readonly TableSpec DiningTable = new(typeof(DiningTable), "dining_table", "id");
    public static readonly TableSpec Dish = new(typeof(Dish), "dish", "id");
    public static readonly TableSpec Operator = new(typeof(Operator), "operator", "id");
    public static readonly TableSpec Order = new(typeof(Order), "order", "id");
    public static readonly TableSpec OrderItem = new(typeof(OrderItem), "order_item", "id");
    public static readonly TableSpec OrderSeq = new(typeof(OrderSeq), "order_seq", "biz_date");
    public static readonly TableSpec PayLog = new(typeof(PayLog), "pay_log", "id");
    public static readonly TableSpec PayTransaction = new(typeof(PayTransaction), "pay_transaction", "id");
    public static readonly TableSpec PrintLog = new(typeof(PrintLog), "print_log", "id");
    public static readonly TableSpec PrintTicket = new(typeof(PrintTicket), "print_ticket", "id");
    public static readonly TableSpec Printer = new(typeof(Printer), "printer", "id");
    public static readonly TableSpec Setting = new(typeof(Setting), "setting", "key");

    public static readonly IReadOnlyList<TableSpec> All =
    [
        Category,
        CategoryPrinter,
        DiningTable,
        Dish,
        Operator,
        Order,
        OrderItem,
        OrderSeq,
        PayLog,
        PayTransaction,
        PrintLog,
        PrintTicket,
        Printer,
        Setting
    ];
}

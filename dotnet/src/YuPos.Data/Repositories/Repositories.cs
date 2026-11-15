using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 仓储集合：一处持有全部 13 张表的仓储。
///
/// <para>用法上把它当成"这一份数据库连接的读写入口"，由上层（App / 领域服务）持有，
/// 不要到处 new 仓储 —— 那样很容易忘记传同一条连接，导致事务失效。</para>
/// </summary>
public sealed class Repositories
{
    public Repositories(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connection = connection;

        Categories = new SqliteRepository<Category>(connection, Tables.Category.Table, Tables.Category.KeyColumn);
        CategoryPrinters = new CategoryPrinterRepository(connection);
        DiningTables = new SqliteRepository<DiningTable>(connection, Tables.DiningTable.Table, Tables.DiningTable.KeyColumn);
        Dishes = new SqliteRepository<Dish>(connection, Tables.Dish.Table, Tables.Dish.KeyColumn);
        Operators = new SqliteRepository<Operator>(connection, Tables.Operator.Table, Tables.Operator.KeyColumn);
        OrderSeqs = new SqliteRepository<OrderSeq>(connection, Tables.OrderSeq.Table, Tables.OrderSeq.KeyColumn);
        PayLogs = new SqliteRepository<PayLog>(connection, Tables.PayLog.Table, Tables.PayLog.KeyColumn);
        PayTransactions = new PayTransactionRepository(connection);
        PrintLogs = new SqliteRepository<PrintLog>(connection, Tables.PrintLog.Table, Tables.PrintLog.KeyColumn);
        PrintTickets = new PrintTicketStore();
        Printers = new SqliteRepository<Printer>(connection, Tables.Printer.Table, Tables.Printer.KeyColumn);
        Settings = new SqliteRepository<Setting>(connection, Tables.Setting.Table, Tables.Setting.KeyColumn);
        Orders = new OrderRepository(connection);
        OrderItems = new OrderItemRepository(connection);
        Reconciliation = new ReconciliationRepository(connection);
    }

    public SqliteConnection Connection { get; }

    public SqliteRepository<Category> Categories { get; }

    public CategoryPrinterRepository CategoryPrinters { get; }

    public SqliteRepository<DiningTable> DiningTables { get; }

    public SqliteRepository<Dish> Dishes { get; }

    public SqliteRepository<Operator> Operators { get; }

    public OrderRepository Orders { get; }

    public OrderItemRepository OrderItems { get; }

    public SqliteRepository<OrderSeq> OrderSeqs { get; }

    public SqliteRepository<PayLog> PayLogs { get; }

    public PayTransactionRepository PayTransactions { get; }

    public SqliteRepository<PrintLog> PrintLogs { get; }

    public PrintTicketStore PrintTickets { get; }

    public SqliteRepository<Printer> Printers { get; }

    public SqliteRepository<Setting> Settings { get; }

    /// <summary>对账专用查询（订单 × 流水合起来看，通用仓储做不到）</summary>
    public ReconciliationRepository Reconciliation { get; }
}

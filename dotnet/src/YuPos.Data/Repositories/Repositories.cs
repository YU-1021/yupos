using Microsoft.Data.Sqlite;
using YuPos.Data.Sqlite;
using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 仓储集合：一处持有**当前还在库里的 7 张表**的读写入口。
///
/// <para>用法上把它当成"这一份数据库连接的读写入口"，由上层（App / 领域服务）持有，
/// 不要到处 new 仓储 —— 那样很容易忘记传同一条连接，导致事务失效。</para>
///
/// <para>
/// <b>为什么不再有 Categories / Dishes / DiningTables / Operators / Printers / Settings</b>：
/// v3 之后这 7 张配置表已经删了（菜单在 <c>menu.json</c>，其余在 <c>app-config.json</c>）。
/// 它们的仓储还留着，等于给了两条读写同一件事的路 ——
/// 谁哪天不小心用 <c>Repositories.Operators</c> 读一次，就会拿到"表不存在"或者
/// 更糟：读到迁移前留下的旧值，与配置文件里的真值打架。
/// 需要读旧表的地方（<c>MenuFile.FromDatabase</c> / <c>AppConfigFile.FromDatabase</c>）
/// 直接用 <see cref="Connection"/> 判断"表在不在"，那才是它们的真实语义。
/// </para>
/// </summary>
public sealed class Repositories
{
    public Repositories(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connection = connection;

        OrderSeqs = new SqliteRepository<OrderSeq>(connection, Tables.OrderSeq.Table, Tables.OrderSeq.KeyColumn);
        PayLogs = new SqliteRepository<PayLog>(connection, Tables.PayLog.Table, Tables.PayLog.KeyColumn);
        PayTransactions = new PayTransactionRepository(connection);
        PrintLogs = new SqliteRepository<PrintLog>(connection, Tables.PrintLog.Table, Tables.PrintLog.KeyColumn);
        PrintTickets = new PrintTicketStore();
        Orders = new OrderRepository(connection);
        OrderItems = new OrderItemRepository(connection);
        Reconciliation = new ReconciliationRepository(connection);
    }

    public SqliteConnection Connection { get; }

    public OrderRepository Orders { get; }

    public OrderItemRepository OrderItems { get; }

    public SqliteRepository<OrderSeq> OrderSeqs { get; }

    public SqliteRepository<PayLog> PayLogs { get; }

    public PayTransactionRepository PayTransactions { get; }

    public SqliteRepository<PrintLog> PrintLogs { get; }

    public PrintTicketStore PrintTickets { get; }

    /// <summary>对账专用查询（订单 × 流水合起来看，通用仓储做不到）</summary>
    public ReconciliationRepository Reconciliation { get; }
}

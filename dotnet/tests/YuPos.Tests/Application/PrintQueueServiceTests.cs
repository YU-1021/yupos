using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印队列（<see cref="PrintQueueService"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>测的是"能不能安全地管"</b>，不是界面长什么样。
/// 最要紧的一条：<b>成功的厨房单不许重打</b> —— 重打会让后厨再做一份，
/// 那是真金白银的损耗，而且没人会立刻发现。
/// </para>
/// <para>
/// 另一个容易搞错的地方：<b>汇总不受状态筛选影响</b>。
/// 如果跟着筛选变，筛到"已打印"时待打印就显示 0，看着像"没有待办"，
/// 实际上有一堆没人处理。
/// </para>
/// </remarks>
public class PrintQueueServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "pq-" + Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private readonly PrintService _printing;
    private readonly PrintQueueService _queue;

    public PrintQueueServiceTests()
    {
        Directory.CreateDirectory(_outDir);
        _db.CreateService();

        // Dev 模式：投递写模拟文件，不碰真打印机。
        // 存成字段：有些用例要临时切到 Prod 造"真失败"，再把模式切回来补打。
        _settings = new AppSettings();
        _settings.App.Mode = AppMode.Dev;
        _settings.Printer.SimulateDir = _outDir;
        _settings.Normalize();

        _printing = new PrintService(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(_settings.App.Mode), _outDir),
            _settings,
            _db.Menu,
            _db.Config);

        _queue = new PrintQueueService(_db.Repositories, _printing, () => _db.Now);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "测试清理：临时目录删不掉不该让测试失败。")]
    public void Dispose()
    {
        _db.Dispose();

        try
        {
            if (Directory.Exists(_outDir))
            {
                Directory.Delete(_outDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    /// <summary>库里时间统一存这个格式（与 AppTime 一致，避免受系统区域设置影响）</summary>
    private static string Db(DateTime value) => AppTime.ToDbText(value);

    private static string Day(DateTime value) =>
        value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>造一条工单（订单必须有，工单的 order_id 有外键）</summary>
    private long Ticket(
        string status,
        string type = ItemChangeType.Normal,
        string? createdAt = null,
        string? errMsg = null,
        long? printerId = null,
        string printerName = "厨房机")
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        return _db.Repositories.PrintTickets.Insert(new PrintTicket
        {
            OrderId = order.Id,
            TicketNo = $"K{DateTime.Now.Ticks % 1000000}-{_db.Repositories.PrintTickets.Count() + 1}",
            TicketType = type,
            PrinterId = printerId,
            PrinterName = printerName,
            PaperCols = 48,
            ItemCount = 1,
            ItemsJson = "[]",
            PrintMode = TicketPrintMode.Auto,
            Status = status,
            ErrMsg = errMsg,
            CreatedAt = createdAt ?? Db(_db.Now)
        });
    }

    private PrintQueueResult Query(
        string? status = null,
        string? from = null,
        string? to = null,
        string? keyword = null) =>
        _queue.Query(new PrintQueueQuery(status, from, to, keyword));

    // ─────────────────────────── 查询 ───────────────────────────

    /// <summary>
    /// **不按日期过滤**：队列是内存数据，只看"当下这批"，很早的单照样列出来。
    /// </summary>
    [Fact]
    public void 不按日期过滤()
    {
        var now = _db.Now;
        Ticket(TicketStatus.Success, createdAt: Db(now.AddDays(-1)));
        Ticket(TicketStatus.Success, createdAt: Db(now.AddDays(-30)));

        var result = Query();

        Assert.Equal(2, result.Totals.All);
        Assert.Equal(2, result.Rows.Count);
    }

    [Fact]
    public void 按状态筛选()
    {
        Ticket(TicketStatus.Fail, errMsg: "打印机离线");
        Ticket(TicketStatus.Success);
        Ticket(TicketStatus.Success);

        Assert.Equal(2, Query(TicketStatus.Success).Rows.Count);
        Assert.Single(Query(TicketStatus.Fail).Rows);
        Assert.Equal(3, Query().Rows.Count);
    }

    /// <summary>筛一个是"全部"的意思，不能被当成未知值报错。</summary>
    [Fact]
    public void 全部状态不作筛选()
    {
        Ticket(TicketStatus.Success);
        Ticket(TicketStatus.Fail, errMsg: "x");

        Assert.Equal(2, Query("ALL").Rows.Count);
        Assert.Equal(2, Query(null).Rows.Count);
    }

    /// <summary>未知状态值要报错，不能悄悄忽略 —— 否则"筛了跟没筛一样"。</summary>
    [Fact]
    public void 未知状态值报错()
    {
        Assert.Throws<DomainValidationException>(() => Query("DONE"));
    }

    /// <summary>
    /// **汇总不随状态筛选变化**。这条要是错了，收银员会以为没有待办。
    /// </summary>
    [Fact]
    public void 汇总不受状态筛选影响()
    {
        Ticket(TicketStatus.Fail, errMsg: "离线");
        Ticket(TicketStatus.Fail, errMsg: "离线");
        Ticket(TicketStatus.Success);

        var filtered = Query(TicketStatus.Success);

        Assert.Single(filtered.Rows);              // 列表只有成功的
        Assert.Equal(3, filtered.Totals.All);      // 汇总仍是全部
        Assert.Equal(2, filtered.Totals.Fail);     // 失败数没被筛掉
        Assert.Equal(2, filtered.Totals.NeedsAttention);
    }

    [Fact]
    public void 关键字命中工单号与桌号()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _db.Repositories.PrintTickets.Insert(new PrintTicket
        {
            OrderId = order.Id,
            TicketNo = "K20261114-0007",
            TicketType = ItemChangeType.Normal,
            PrinterName = "厨房机",
            PaperCols = 48,
            ItemCount = 1,
            ItemsJson = "[]",
            Status = TicketStatus.Success,
            CreatedAt = Db(_db.Now)
        });

        Ticket(TicketStatus.Success);

        // 工单号是唯一的 → 只中一张
        var byTicketNo = Assert.Single(Query(keyword: "0007").Rows);
        Assert.Equal("K20261114-0007", byTicketNo.TicketNo);

        // 订单号也是唯一的 → 只中一张
        var byOrderNo = Assert.Single(Query(keyword: order.OrderNo).Rows);
        Assert.Equal(order.OrderNo, byOrderNo.OrderNo);

        // 桌号会命中同一桌的多张单（这里两张都是 6 号桌）
        Assert.Equal(2, Query(keyword: order.TableNo!).Rows.Count);

        // 空关键字等于不筛
        Assert.Equal(2, Query(keyword: string.Empty).Rows.Count);
    }

    /// <summary>
    /// 造一张**真实的**失败工单：生产模式投给不存在的打印机。
    /// </summary>
    /// <remarks>
    /// 不用手搓 <c>PrintTicket</c> 的原因：补打要靠工单里的明细快照重排内容，
    /// 手搓的工单 <c>items_json = "[]"</c>，补打只会得到"明细已不在订单里"，
    /// 那样测出来的"能重打"是假的。
    /// </remarks>
    private long BuildFailedKitchenTicket()
    {
        _settings.App.Mode = AppMode.Prod;
        _settings.Normalize();

        _db.SeedKitchenPrinter("绝对不存在的打印机-XYZ", usage: PrinterUsage.Kitchen);

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        _printing.SendKitchen(order.Id, _db.OperatorId);

        // PrintService 用的是真实时钟，而本测试的假时钟停在 2026-10-31；
        // 不对齐时间，工单会落在"默认近 7 天"窗口外面，查都查不到
        foreach (var ticket in _db.Repositories.PrintTickets.All().Where(x => x.OrderId == order.Id))
        {
            ticket.CreatedAt = Db(_db.Now);
            _db.Repositories.PrintTickets.Update(ticket, ticket.Id);
        }

        return order.Id;
    }

    // ─────────────────────────── 重打规则 ───────────────────────────

    /// <summary>
    /// **成功的厨房单不许重打** —— 后厨会重复出菜。
    /// </summary>
    [Fact]
    public void 成功的厨房单不许重打()
    {
        var id = Ticket(TicketStatus.Success);

        var row = Assert.Single(Query().Rows);
        Assert.False(row.CanReprint);
        Assert.NotNull(row.ReprintBlockedReason);
        Assert.Contains("重复出菜", row.ReprintBlockedReason!, StringComparison.Ordinal);

        // 服务层也要挡（按钮灰了不代表绕不过去）
        Assert.Throws<DomainValidationException>(
            () => _queue.Reprint(id, _db.OperatorId));
    }

    [Fact]
    public void 失败的单可以重打()
    {
        // **走真实流程造失败单**：生产模式 + 一台不存在的打印机 → SendKitchen 必然失败。
        // 这样工单里带的是真实明细快照（补打要靠它重排内容），
        // 而不是我手搓一行假工单 —— 手搓的没有明细，补打会报"明细已不在订单里"。
        var order = BuildFailedKitchenTicket();

        var row = Assert.Single(Query().Rows);
        Assert.Equal(TicketStatus.Fail, row.Status);
        Assert.True(row.CanReprint);
        Assert.Null(row.ReprintBlockedReason);
        Assert.True(row.CanVoid);

        // 切回 Dev（写模拟文件）再补打 —— 相当于"把打印机换好了再打一遍"
        _settings.App.Mode = AppMode.Dev;
        _settings.Normalize();

        var outcome = _queue.Reprint(row.Id, _db.OperatorId);

        Assert.Contains("已补打", outcome.Message, StringComparison.Ordinal);

        // 补打成功后这张单不再挂在待办里
        Assert.Empty(Query(TicketStatus.Fail).Rows);

        // 订单本身没被动过
        Assert.NotNull(_db.Orders.GetDetail(order));
    }

    /// <summary>
    /// **补打失败不许被数成成功**。
    /// </summary>
    /// <remarks>
    /// <see cref="PrintQueueService.ReprintAllFailed"/> 原来看的是
    /// <c>outcome.Dispatched</c>，而那个字段在三个返回点上写死传 true，
    /// 于是"一张都没打出来"也报"已补打 N 张，全部成功"。
    /// 反向验证点：把判断改回 <c>!= PrintVerdict.NotDelivered</c>，这条用例必红。
    /// </remarks>
    [Fact]
    public void 补打全失败时不许报全部成功()
    {
        // 生产模式 + 不存在的打印机：补打必然一张都出不来
        BuildFailedKitchenTicket();

        var result = _queue.ReprintAllFailed(_db.OperatorId);

        Assert.Equal(0, result.Ok);
        Assert.True(result.Failed >= 1);
        Assert.Contains("仍有", result.Message, StringComparison.Ordinal);

        // 仍挂在待办里，等人处理
        Assert.NotEmpty(Query(TicketStatus.Fail).Rows);
    }

    /// <summary>
    /// "已提交未确认"要算进待处理，而且要能补打 —— 它多半就是没出来。
    /// </summary>
    /// <remarks>
    /// 以前这张单会直接被写成 SUCCESS（因为 <c>WritePrinter</c> 不报错就算成功），
    /// 于是队列页显示"已打印"，厨房却没有纸，也永远不会出现在待办里。
    /// </remarks>
    [Fact]
    public void 已提交未确认也算待处理且可以补打()
    {
        Ticket(TicketStatus.Unconfirmed, errMsg: "已提交未确认 1 张（请看一眼机器）");

        var result = Query();
        var row = Assert.Single(result.Rows);

        Assert.Equal("已提交未确认", row.StatusText);
        Assert.True(row.CanReprint);
        Assert.True(row.CanVoid);

        // 顶部汇总必须把它算成"要人处理"，否则会出现"队列说没事、厨房少纸"
        Assert.Equal(1, result.Totals.Unconfirmed);
        Assert.Equal(1, result.Totals.NeedsAttention);

        // 自检面板的待补打列表里也要有它。
        // 显式给一个宽窗口：本测试的假时钟停在 2026-10-31，
        // 而 PendingReprints 默认只看最近 3 天（用的是真实时钟），不给窗口会查不到
        Assert.Single(_printing.PendingReprints(TimeSpan.FromDays(3650)));
    }

    [Fact]
    public void 还没结果的不给重打()
    {
        Ticket(TicketStatus.Pending);

        var row = Assert.Single(Query().Rows);

        Assert.False(row.CanReprint);
        Assert.Contains("正在打", row.ReprintBlockedReason!, StringComparison.Ordinal);
    }

    // ─────────────────────────── 作废与清理 ───────────────────────────

    /// <summary>作废只改状态、不删记录，并且从待补打里消失。</summary>
    [Fact]
    public void 作废后不再出现在待办里但记录还在()
    {
        var id = Ticket(TicketStatus.Fail, errMsg: "离线");

        _queue.Void(id);

        var row = Assert.Single(Query().Rows);
        Assert.Equal(TicketStatus.Voided, row.Status);
        Assert.False(row.CanReprint);
        Assert.False(row.CanVoid);

        // 待补打列表（自检面板用的那个）里不该再有它
        Assert.Empty(_printing.PendingReprints());

        // 记录还在
        Assert.NotNull(_db.Repositories.PrintTickets.GetByKey(id));
    }

    [Fact]
    public void 全部标记不再打()
    {
        Ticket(TicketStatus.Fail, errMsg: "a");
        Ticket(TicketStatus.Fail, errMsg: "b");
        Ticket(TicketStatus.Success);

        var count = _queue.VoidAllFailed();

        Assert.Equal(2, count);
        Assert.Equal(2, Query(TicketStatus.Voided).Rows.Count);
        Assert.Single(Query(TicketStatus.Success).Rows);
    }

    /// <summary>
    /// 清空只清**成功且早于 7 天**的；待打印/失败/作废、以及最近 7 天的成功记录一条都不能动。
    /// </summary>
    /// <remarks>
    /// 原来没有时间条件：界面对话框写"清理 7 天前"，实现却把**今天刚打完**的也删了 ——
    /// 想回查"中午那张单打没打"已经查不到，而且工单号按"当天条数+1"生成，删完还会撞号。
    /// 反向验证点：去掉 <c>ClearSuccess</c> 里的时间条件，本用例必红。
    /// </remarks>
    [Fact]
    public void 清空只清成功的不动待办()
    {
        var old = Db(_db.Now.AddDays(-10));
        var fresh = Db(_db.Now.AddHours(-1));

        var oldSuccess = Ticket(TicketStatus.Success, createdAt: old);
        Ticket(TicketStatus.Fail, createdAt: old, errMsg: "x");
        Ticket(TicketStatus.Pending, createdAt: old);
        var freshSuccess = Ticket(TicketStatus.Success, createdAt: fresh);

        var purged = _queue.ClearSuccess();

        // 只有那条 10 天前的成功记录被清
        Assert.Equal(1, purged);
        Assert.Null(_db.Repositories.PrintTickets.GetByKey(oldSuccess));

        // 最近 7 天的成功记录必须留着（"这张单当时打没打"的凭据）
        Assert.NotNull(_db.Repositories.PrintTickets.GetByKey(freshSuccess));

        // 待办一条没少
        var left = _db.Repositories.PrintTickets.All();
        Assert.Contains(left, t => t.Status == TicketStatus.Fail);
        Assert.Contains(left, t => t.Status == TicketStatus.Pending);
    }

    /// <summary>批量重打：逐张处理，失败不中断，并给出逐张原因。</summary>
    [Fact]
    public void 全部重打逐张汇报结果()
    {
        Ticket(TicketStatus.Fail, errMsg: "a");
        Ticket(TicketStatus.Fail, errMsg: "b");

        var result = _queue.ReprintAllFailed(_db.OperatorId);

        Assert.Equal(2, result.Ok + result.Failed);
        Assert.NotEmpty(result.Message);
    }

    /// <summary>起止日期反了自动对调（与订单查询同一约定）。</summary>
    [Fact]
    public void 起止日期反了自动对调()
    {
        var today = _db.Now.Date;

        Ticket(TicketStatus.Success, createdAt: Db(today.AddHours(10)));

        var result = _queue.Query(new PrintQueueQuery(
            From: Day(today),
            To: Day(today)));

        Assert.Single(result.Rows);

        var swapped = _queue.Query(new PrintQueueQuery(
            From: Day(today.AddDays(2)),
            To: Day(today)));

        // 反了也要能查出来，而不是抛异常或返回空
        Assert.Single(swapped.Rows);
    }

    /// <summary>类型翻译：工单里存的是 NORMAL/ADD/VOID，界面要看到中文。</summary>
    [Fact]
    public void 类型翻成中文()
    {
        Assert.Equal("首单", PrintQueueService.TypeTextOf(ItemChangeType.Normal));
        Assert.Equal("加菜单", PrintQueueService.TypeTextOf(ItemChangeType.Add));
        Assert.Equal("退菜单", PrintQueueService.TypeTextOf(ItemChangeType.Void));

        // 不认识的类型原样显示，不要显示空
        Assert.Equal("WHATEVER", PrintQueueService.TypeTextOf("WHATEVER"));
    }
}

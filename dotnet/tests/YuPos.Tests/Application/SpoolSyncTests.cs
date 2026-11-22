using YuPos.Application.Printing;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印队列与 Windows 打印任务同步（<see cref="PrintService.SyncSpoolerStatuses"/>）。
/// </summary>
/// <remarks>
/// <para>
/// 现场问题（店主 2026-11-22）：打印请求发出去了，打印机只是还没响，
/// 投递那一侧等不到确认就显示失败；过一会儿纸出来了，失败提示却一直挂着。
/// </para>
/// <para>
/// 这组用例把"过几秒回来问一句"的四种结果钉死，尤其
/// <b>「查不动」绝不能算成功</b> —— 那是把这套逻辑里最贵的错误。
/// </para>
/// </remarks>
public class SpoolSyncTests : IDisposable
{
    private readonly TempDatabase _db = new();

    private readonly string _outDir = Path.Combine(Path.GetTempPath(), $"yupos-sync-{Guid.NewGuid():N}");

    private readonly AppSettings _settings;

    public SpoolSyncTests()
    {
        _db.CreateService();
        Directory.CreateDirectory(_outDir);

        // 模拟模式：真投递在这里不需要（本组只验核对逻辑）
        _settings = new AppSettings();
        _settings.App.ShopName = "测试大排档";
        _settings.App.Mode = AppMode.Dev;
        _settings.Normalize();
    }

    public void Dispose()
    {
        _db.Dispose();

        if (Directory.Exists(_outDir))
        {
            Directory.Delete(_outDir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>造一张"已提交未确认"的工单（带作业号）</summary>
    private PrintTicket NewUnconfirmedTicket(string jobIds = "42")
    {
        _db.Now = new DateTime(2026, 11, 22, 12, 0, 0);

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var ticket = new PrintTicket
        {
            OrderId = order.Id,
            TicketNo = "K202611220001",
            TicketType = "kitchen",
            ItemCount = 1,
            PrinterName = "GP-80 厨房",
            PaperCols = 48,
            Status = TicketStatus.Unconfirmed,
            ErrMsg = "已提交，但 3 秒内没等到打印完成的确认",
            JobIds = jobIds,
            OperatorId = _db.OperatorId,
            CreatedAt = AppTime.ToDbText(_db.Now)
        };

        var id = _db.Repositories.PrintTickets.Insert(ticket);

        return _db.Repositories.PrintTickets.GetByKey(id)!;
    }

    /// <summary>用假探针建服务：模拟打印后台的回答</summary>
    private PrintService ServiceWith(Func<string, uint, SpoolRecheck> probe) =>
        new(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(_settings.App.Mode), _outDir),
            _settings,
            _db.Menu,
            _db.Config,
            () => _db.Now,
            probe: probe);

    /// <summary>作业已离队：工单转成功、从待补打消失、留下核实时刻。</summary>
    [Fact]
    public void 作业打完后工单自动转成功()
    {
        var ticket = NewUnconfirmedTicket();

        var service = ServiceWith((_, _) => new SpoolRecheck(Completed: true, StillQueued: false, Status: 0, LookupFailed: false, LastError: 0));

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(1, result.Checked);
        Assert.Equal(1, result.Promoted);

        var after = _db.Repositories.PrintTickets.GetByKey(ticket.Id)!;

        Assert.Equal(TicketStatus.Success, after.Status);
        Assert.Null(after.ErrMsg);
        Assert.False(string.IsNullOrWhiteSpace(after.VerifiedAt));

        // 成功之后不该再挂在"待补打"里（否则人会去补一张重复的单）
        Assert.DoesNotContain(service.PendingReprints(), t => t.TicketId == ticket.Id);
    }

    /// <summary>还在队列里排队：状态不动，继续等下一次核对。</summary>
    [Fact]
    public void 还在排队时不动状态()
    {
        var ticket = NewUnconfirmedTicket();

        var service = ServiceWith((_, _) => new SpoolRecheck(false, StillQueued: true, Status: 0, LookupFailed: false, LastError: 0));

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(1, result.StillPrinting);
        Assert.Equal(TicketStatus.Unconfirmed, _db.Repositories.PrintTickets.GetByKey(ticket.Id)!.Status);
    }

    /// <summary>作业带错误位：确认失败，列表里仍然要人看一眼。</summary>
    [Fact]
    public void 作业带错误位时确认失败()
    {
        var ticket = NewUnconfirmedTicket();

        var service = ServiceWith((_, _) => new SpoolRecheck(
            false,
            StillQueued: true,
            Status: SpoolJobStatusBits.PaperOut,
            LookupFailed: false,
            LastError: 0));

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(1, result.Failed);
        Assert.Equal(TicketStatus.Fail, _db.Repositories.PrintTickets.GetByKey(ticket.Id)!.Status);
    }

    /// <summary>
    /// **查不动（权限不足 / 打印后台重启）绝不算成功**。
    /// </summary>
    /// <remarks>
    /// 反向验证点：把 <c>RecheckTicket</c> 里 <c>anyUnknown</c> 的分支删掉，本用例必红。
    /// </remarks>
    [Fact]
    public void 查不动时状态保持不变()
    {
        var ticket = NewUnconfirmedTicket();

        var service = ServiceWith((_, _) => new SpoolRecheck(
            Completed: false,
            StillQueued: false,
            Status: 0,
            LookupFailed: true,
            LastError: 5));

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(1, result.Unknown);
        Assert.Equal(0, result.Promoted);

        var after = _db.Repositories.PrintTickets.GetByKey(ticket.Id)!;

        Assert.Equal(TicketStatus.Unconfirmed, after.Status);
        Assert.Null(after.VerifiedAt);
    }

    /// <summary>幂等：转成功之后不再核对（每 3 秒一次，不能一直查同一张）。</summary>
    [Fact]
    public void 转成功之后不再重复核对()
    {
        NewUnconfirmedTicket();

        var probes = 0;
        var service = ServiceWith((_, _) =>
        {
            probes++;
            return new SpoolRecheck(true, false, 0, false, 0);
        });

        var first = service.SyncSpoolerStatuses();
        var second = service.SyncSpoolerStatuses();

        Assert.Equal(1, first.Promoted);
        Assert.Equal(0, second.Checked);
        Assert.Equal(1, probes);
    }

    /// <summary>没有作业号的工单（模拟打印 / 关掉送达确认）跳过，不去查后台。</summary>
    [Fact]
    public void 没有作业号的工单不核对()
    {
        NewUnconfirmedTicket(jobIds: string.Empty);

        var service = ServiceWith((_, _) => throw new InvalidOperationException("不该被调用"));

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(0, result.Checked);
    }

    /// <summary>多个作业号：只要还有一张在排队，就还没打完。</summary>
    [Fact]
    public void 多个作业里还有在排队的就不算全部完成()
    {
        var ticket = NewUnconfirmedTicket(jobIds: "41,42");

        var service = ServiceWith((_, jobId) => jobId == 41
            ? new SpoolRecheck(true, false, 0, false, 0)              // 41 已离队
            : new SpoolRecheck(false, StillQueued: true, Status: 0, LookupFailed: false, LastError: 0)); // 42 还在排

        var result = service.SyncSpoolerStatuses();

        Assert.Equal(1, result.StillPrinting);
        Assert.Equal(TicketStatus.Unconfirmed, _db.Repositories.PrintTickets.GetByKey(ticket.Id)!.Status);
    }
}

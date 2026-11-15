using YuPos.Application.Printing;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印失败与手动补打（用户 2026-11-01 定稿：**失败不自动重试，改成手动重打**）。
/// </summary>
/// <remarks>
/// <para>
/// 不自动重试的理由：打印机离线时挂在那里反复重试，会变成"人不知道、机器在偷偷重试"，
/// 而厨房那边的真实情况是"纸根本没出来"。与其让程序猜，不如把没打出来的单摆在人面前。
/// </para>
/// <para>
/// 所以这里要钉住三件事：失败的单会进列表、补打成功后从列表消失、
/// 打印类型（自动/手动/补打）在工单上分得清。
/// </para>
/// </remarks>
public class PrintReprintTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "rp-" + Guid.NewGuid().ToString("N"));

    public PrintReprintTests()
    {
        Directory.CreateDirectory(_outDir);
        _db.CreateService();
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

    private AppSettings SimulateSettings()
    {
        var settings = new AppSettings();
        settings.App.Mode = AppMode.Dev;
        settings.Printer.SimulateDir = _outDir;
        settings.Normalize();

        return settings;
    }

    private PrintService CreateService(Printer? printer = null)
    {
        // 生产模式 + 不存在的打印机名 → 投递必然失败，用来造"打失败"的现场
        var settings = SimulateSettings();

        return new PrintService(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(settings.App.Mode), _outDir),
            settings,
            _db.Menu,
            _db.Config);
    }

    /// <summary>造一张必然失败的厨房单（生产模式下投给不存在的打印机）</summary>
    private long FailOneKitchenTicket()
    {
        var settings = SimulateSettings();
        settings.App.Mode = AppMode.Prod;
        settings.Normalize();

        _db.SeedKitchenPrinter("绝对不存在的打印机-XYZ", usage: PrinterUsage.Kitchen);

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var service = new PrintService(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(settings.App.Mode), _outDir),
            settings,
            _db.Menu,
            _db.Config);

        service.SendKitchen(order.Id, _db.OperatorId);

        return order.Id;
    }

    [Fact]
    public void 打印失败的工单会进待补打列表()
    {
        var orderId = FailOneKitchenTicket();

        var pending = CreateService().PendingReprints();

        var job = Assert.Single(pending);

        Assert.Equal(orderId, job.OrderId);
        Assert.Equal(1, job.ItemCount);
        Assert.Equal("绝对不存在的打印机-XYZ", job.PrinterName);

        // 失败原因要能看到，否则没法排障
        Assert.NotEmpty(job.Error);
    }

    /// <summary>模拟模式下打印必然成功，待补打列表就该是空的。</summary>
    [Fact]
    public void 打印成功不会进待补打列表()
    {
        _db.SeedKitchenPrinter("厨房打印机");

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        CreateService().SendKitchen(order.Id, _db.OperatorId);

        Assert.Empty(CreateService().PendingReprints());
    }

    /// <summary>
    /// 补打成功之后，原来那张失败工单从待补打列表里消失。
    /// </summary>
    /// <remarks>
    /// 否则一张已经补过的单会永远挂在列表上，久了就没人看了 ——
    /// 那这个列表还不如没有。
    /// </remarks>
    [Fact]
    public void 补打成功后从待补打列表消失()
    {
        FailOneKitchenTicket();

        var pending = Assert.Single(CreateService().PendingReprints());

        // 补打走模拟模式（Dev）：这次能打出来
        var outcome = CreateService().ReprintTicket(pending.TicketId, _db.OperatorId);

        Assert.True(outcome.Ok);
        Assert.Empty(CreateService().PendingReprints());
    }

    /// <summary>
    /// 补打**不会**新建一张工单，它重发的是原来那张。
    /// </summary>
    /// <remarks>
    /// 这一点值得钉住：如果补打每次都新建工单，回查时同一张纸会出现好几条记录，
    /// 分不清"哪次才真打出来了"。
    /// </remarks>
    [Fact]
    public void 补打重发原工单而不是新建()
    {
        _db.SeedKitchenPrinter("厨房打印机");

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var first = CreateService().SendKitchen(order.Id, _db.OperatorId);

        var ticketCountBefore = _db.Repositories.PrintTickets.All().Count;

        // 补打只对"没打出来"的单有意义：先把工单标成失败（真实现场是打印机离线）
        var ticket = _db.Repositories.PrintTickets.GetByKey(first.TicketIds[0])!;
        ticket.Status = "FAIL";
        ticket.ErrMsg = "测试：模拟打印机离线";
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        var again = CreateService().ReprintTicket(first.TicketIds[0], _db.OperatorId);

        Assert.Equal(first.TicketIds[0], Assert.Single(again.TicketIds));
        Assert.Equal(ticketCountBefore, _db.Repositories.PrintTickets.All().Count);
    }

    /// <summary>自动出单的工单记成 AUTO（不是手动、也不是补打）。</summary>
    [Fact]
    public void 自动出单的工单记成AUTO()
    {
        _db.SeedKitchenPrinter("厨房打印机");

        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var outcome = CreateService().SendKitchen(order.Id, _db.OperatorId);

        var ticket = _db.Repositories.PrintTickets.GetByKey(outcome.TicketIds[0])!;

        Assert.Equal(TicketPrintMode.Auto, ticket.PrintMode);
        Assert.Equal("SUCCESS", ticket.Status);
    }

    /// <summary>很久以前的失败单不会一直堆在列表里。</summary>
    [Fact]
    public void 只列最近几天的失败单()
    {
        FailOneKitchenTicket();

        var pending = Assert.Single(CreateService().PendingReprints());

        // 把这张工单的时间往前挪 10 天
        var ticket = _db.Repositories.PrintTickets.GetByKey(pending.TicketId)!;
        ticket.CreatedAt = AppTime.ToDbText(DateTime.Now.AddDays(-10));
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        Assert.Empty(CreateService().PendingReprints());
    }
}

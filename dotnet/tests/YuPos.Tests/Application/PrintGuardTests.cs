using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 出单与补打的两道守卫（审计 S6 / S10）。
/// </summary>
/// <remarks>
/// <para>
/// <b>S6</b>：全部退掉的菜不该出纸。原来计划层对"原始行"只判
/// <c>PrintedQty &lt; Qty</c>（加菜行有 <c>EffectiveQty &gt; 0</c>，原始行漏了），
/// 打印层再补一刀 <c>Math.Max(1, EffectiveQty)</c> —— 账上 0 元、厨房白做一份。
/// </para>
/// <para>
/// <b>S10</b>：已打成功的工单不许补打。这条规则原来只装在队列页那一层，
/// 首页"待补打"卡片直接调 <c>PrintService.ReprintTicket</c>，绕过去了 —— 双击一次就是多做一份菜。
/// </para>
/// </remarks>
public class PrintGuardTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "pg-" + Guid.NewGuid().ToString("N"));
    private readonly PrintService _printing;

    public PrintGuardTests()
    {
        Directory.CreateDirectory(_outDir);
        _db.CreateService();

        // Dev 模式：投递写模拟文件，不碰真打印机（写成功 = 已确认出纸）
        var settings = new AppSettings();
        settings.App.Mode = AppMode.Dev;
        settings.Printer.SimulateDir = _outDir;
        settings.Normalize();

        _printing = new PrintService(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(settings.App.Mode), _outDir),
            settings,
            _db.Menu,
            _db.Config);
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

        GC.SuppressFinalize(this);
    }

    /// <summary>点单 → 全部退掉 → 出单：**一张纸都不该出来**。</summary>
    [Fact]
    public void 全退掉的菜不出纸()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, line.EffectiveQty, _db.OperatorId);

        var outcome = _printing.SendKitchen(order.Id, _db.OperatorId);

        // 只剩退菜 → 不出纸（店家自己去厨房把原来那张拿走）
        Assert.Equal(PrintVerdict.NothingToDo, outcome.Verdict);
        Assert.Empty(_db.Repositories.PrintTickets.All());
        Assert.Empty(_db.Repositories.PrintLogs.All());
    }

    /// <summary>计划层也不该把"已退光"的原始行排进首菜单。</summary>
    [Fact]
    public void 已退光的原始行不进首菜单计划()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, line.EffectiveQty, _db.OperatorId);

        var plan = KitchenTicketPlanner.Plan(_db.Orders.GetDetail(order.Id)!.Lines);

        Assert.Empty(plan.Normal);
        Assert.Empty(plan.Additions);
    }

    /// <summary>正常出单之后，同一张工单**不许**再补打（会让厨房再做一份）。</summary>
    [Fact]
    public void 已打成功的工单不许补打()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);

        var sent = _printing.SendKitchen(order.Id, _db.OperatorId);
        Assert.Equal(PrintVerdict.AllDelivered, sent.Verdict);

        // 首页"待补打"卡片走的就是这个方法，不经过队列页
        var ex = Assert.Throws<DomainValidationException>(
            () => _printing.ReprintTicket(sent.TicketIds[0], _db.OperatorId));

        Assert.Contains("重复出菜", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>已作废（不再打）的也不许补打。</summary>
    [Fact]
    public void 已作废的工单不许补打()
    {
        var order = _db.Orders.CreateOrder(_db.CartWithStandardDish(), _db.OperatorId);
        var sent = _printing.SendKitchen(order.Id, _db.OperatorId);

        var ticket = _db.Repositories.PrintTickets.GetByKey(sent.TicketIds[0])!;
        ticket.Status = "VOIDED";
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        Assert.Throws<DomainValidationException>(
            () => _printing.ReprintTicket(sent.TicketIds[0], _db.OperatorId));
    }
}

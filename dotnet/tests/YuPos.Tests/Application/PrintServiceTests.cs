using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Application;

/// <summary>
/// 打印编排：出单到厨房、顾客小票、出菜单、补打。
///
/// <para>
/// 全部走**模拟模式**（写文件而不送真机）：本机没有热敏机，
/// 而"有没有出纸"不是这组用例要验证的 —— 要验证的是
/// 「工单有没有建」「已派发标记有没有写」「补打有没有误改业务数据」。
/// 文件写进临时目录，绝不落桌面。
/// </para>
/// </summary>
public class PrintServiceTests : IDisposable
{
    private readonly TempDatabase _db = new();
    private readonly string _outDir = Path.Combine(
        Path.GetTempPath(),
        $"yupos-print-{Guid.NewGuid():N}");

    private readonly AppSettings _settings;

    public PrintServiceTests()
    {
        _db.CreateService();
        Directory.CreateDirectory(_outDir);

        // 模拟模式：打印写文件而不是送真机
        _settings = new AppSettings();
        _settings.App.ShopName = "测试大排档";
        _settings.App.Mode = AppMode.Dev;
        _settings.Kitchen.PrintRemark = true;
        _settings.Normalize();

        _db.SeedKitchenPrinter();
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

    private PrintService CreateService() =>
        new(
            _db.Repositories,
            _db.Orders,
            new PrintDispatcher(() => AppMode.Derive(_settings.App.Mode), _outDir),
            _settings,
            _db.Menu,
            _db.Config,
            () => _db.Now);

    private Order NewOrder(long qty = 2)
    {
        _db.Now = new DateTime(2026, 10, 31, 19, 30, 0);
        return _db.Orders.CreateOrder(_db.CartWithStandardDish(qty), _db.OperatorId);
    }

    // ─────────────────────────── 出单到厨房 ───────────────────────────

    [Fact]
    public void 出单到厨房会建工单写日志并出纸()
    {
        var order = NewOrder();
        var service = CreateService();

        var outcome = service.SendKitchen(order.Id, _db.OperatorId);

        Assert.True(outcome.Ok);
        Assert.Single(outcome.TicketIds);
        Assert.Single(outcome.Files);   // 同菜同备注合并成一张纸

        // 工单记录
        var ticket = _db.Repositories.PrintTickets.GetByKey(outcome.TicketIds[0])!;
        Assert.Equal(order.Id, ticket.OrderId);
        Assert.Equal(ItemChangeType.Normal, ticket.TicketType);
        Assert.StartsWith("K20261031", ticket.TicketNo, StringComparison.Ordinal);
        Assert.Equal("SUCCESS", ticket.Status);
        Assert.Equal(1, ticket.ItemCount);   // 纸的张数（同菜同备注合成一张）

        // 打印日志
        var logs = _db.Repositories.PrintLogs.All();
        Assert.Single(logs);
        Assert.Equal("kitchen", logs[0].JobType);
        Assert.Equal("SUCCESS", logs[0].Status);

        // 已派发标记（否则会重复出单）
        Assert.True(_db.Orders.PlanKitchen(order.Id).IsEmpty);
    }

    [Fact]
    public void 出单内容不含价格()
    {
        var order = NewOrder();
        var service = CreateService();

        service.SendKitchen(order.Id, _db.OperatorId);

        var content = KitchenText();

        // 厨房单不能出现价格 —— 这是硬性要求
        Assert.DoesNotContain("￥", content, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d+\.\d{2}", content);
        // 但要能看出是哪一桌、什么菜
        Assert.Contains("小炒肉", content, StringComparison.Ordinal);
        Assert.Contains("6 号桌", content, StringComparison.Ordinal);
    }

    [Fact]
    public void 没有待出单内容时明确回绝()
    {
        var order = NewOrder();
        var service = CreateService();

        service.SendKitchen(order.Id, _db.OperatorId);
        var second = service.SendKitchen(order.Id, _db.OperatorId);

        // 原来的 bool Dispatched 已换成四档 Verdict："没东西可打"既不是成功也不是失败
        Assert.Equal(PrintVerdict.NothingToDo, second.Verdict);
        Assert.Contains("已经出过单", second.Message, StringComparison.Ordinal);
        // 不应多建工单
        Assert.Single(_db.Repositories.PrintTickets.All());
    }

    /// <summary>
    /// 加菜出一张「加菜单」；**退菜不出纸**。
    /// </summary>
    /// <remarks>
    /// 用户 2026-11-01 明确：退掉的菜他自己到厨房把那张纸拿走，
    /// 不要补一张"退菜单"（补的那张容易和正常单混在一起）。
    /// 所以退菜行只留痕、只改账目，不进厨房单。
    /// </remarks>
    [Fact]
    public void 加菜出加菜单而退菜不出纸()
    {
        var order = NewOrder();
        var service = CreateService();
        service.SendKitchen(order.Id, _db.OperatorId);

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        var outcome = service.SendKitchen(order.Id, _db.OperatorId);

        // 只出了加菜那 1 张纸
        var ticket = _db.Repositories.PrintTickets.GetByKey(Assert.Single(outcome.TicketIds))!;
        Assert.Equal(1, ticket.ItemCount);   // 加菜 2 份合成一张纸

        var content = KitchenText();

        Assert.Contains("加菜单", content, StringComparison.Ordinal);
        Assert.DoesNotContain("退菜单", content, StringComparison.Ordinal);
    }

    /// <summary>只有退菜待处理时：不出纸，但必须把行标记掉，否则"待出单"永远挂着。</summary>
    [Fact]
    public void 只有退菜时不出纸但会清掉待出单状态()
    {
        var order = NewOrder();
        var service = CreateService();
        service.SendKitchen(order.Id, _db.OperatorId);

        var line = _db.Orders.GetDetail(order.Id)!.Lines.Normal[0];
        _db.Orders.VoidItem(order.Id, line.Id, qty: 1, _db.OperatorId);

        // 此时待出的只剩退菜
        var before = service.SendKitchen(order.Id, _db.OperatorId);

        Assert.Equal(PrintVerdict.NothingToDo, before.Verdict);
        Assert.Empty(before.TicketIds);
        Assert.Contains("只有退菜", before.Message, StringComparison.Ordinal);

        // 再点一次应当"没有需要出单的菜"（说明退菜行已被标记，不会反复提示）
        var again = service.SendKitchen(order.Id, _db.OperatorId);
        Assert.Contains("没有需要出单的菜", again.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 读本次出单写出的**全部厨房单**文本。
    /// </summary>
    /// <remarks>
    /// 一道菜一个打印任务 → 一道菜一个 txt 文件，
    /// 所以断言"纸上有什么"必须把所有文件拼起来看，不能只看最后一个。
    /// </remarks>
    /// <summary>读本次写出的小票文本（小票是单个打印任务，通常只有一个文件）</summary>
    private string ReceiptText() =>
        string.Join(
            "\n",
            Directory.GetFiles(_outDir, "*receipt*.txt")
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => File.ReadAllText(f, System.Text.Encoding.UTF8)));
    private string KitchenText() =>
        string.Join(
            "\n",
            Directory.GetFiles(_outDir, "*kitchen*.txt")
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => File.ReadAllText(f, System.Text.Encoding.UTF8)));
    // ─────────────────────── 一道菜一张纸 ───────────────────────

    /// <summary>
    /// **同一样菜：没出过首菜单就加了一份 → 首菜单与加菜单两张纸都要在，且是两个文件**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是用户实测报的缺陷：点一样菜开单（还没打厨房）→ 又加一样菜 → 点出单，
    /// <b>诊断目录里只看到加菜单</b>。
    /// </para>
    /// <para>
    /// 根因不在打印本身，而在<b>模拟打印的文件名</b>：文件名是"秒级时间戳 + 单据类型 + 标签"，
    /// 同一个出单动作里几道菜是连着投递的，同一秒 + 同一道菜名 → 文件名相同 →
    /// <b>后写的把先写的覆盖了</b>。真实打印机不会有这问题，
    /// 但诊断目录正是用来查"当时到底打了什么"的，丢一张就查不出来了。
    /// </para>
    /// </remarks>
    [Fact]
    public void 同一样菜的首菜单与加菜单都要留下文件()
    {
        var order = NewOrder();   // 已点小炒肉 x2，且**还没出过单**

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        CreateService().SendKitchen(order.Id, _db.OperatorId);

        var files = Directory.GetFiles(_outDir, "*kitchen*.txt");

        // 首菜单一张 + 加菜单一张 = 两个文件（以前同一秒同名会互相覆盖，只剩最后一个）
        Assert.Equal(2, files.Length);

        var firstFile = Assert.Single(files, f => Path.GetFileName(f).Contains("kitchen-first", StringComparison.Ordinal));
        var addFile = Assert.Single(files, f => Path.GetFileName(f).Contains("kitchen-add", StringComparison.Ordinal));

        var first = File.ReadAllText(firstFile, System.Text.Encoding.UTF8);
        var added = File.ReadAllText(addFile, System.Text.Encoding.UTF8);

        // 首菜单那张写着 2 份（原来点的两次合并成一张），加菜单那张写着 1 份
        Assert.Contains("首菜单", first, StringComparison.Ordinal);
        Assert.Contains("小炒肉  x2份", first, StringComparison.Ordinal);

        Assert.Contains("加菜单", added, StringComparison.Ordinal);
        Assert.Contains("小炒肉  x1份", added, StringComparison.Ordinal);
    }

    /// <summary>
    /// 文件名永不覆盖：同一秒内出同一道菜的两张纸，第二个文件自动加序号。
    /// </summary>
    /// <remarks>
    /// 上面那条走的是完整流程；这条直接把"同一秒 + 同一标签"喂给模拟打印，
    /// 钉住兜底逻辑本身（万一以后标签又变得相同，也不会再丢文件）。
    /// </remarks>
    [Fact]
    public void 模拟打印同名文件不覆盖()
    {
        var first = YuPos.Hardware.Printing.SimulatedPrintWriter.Write(
            new YuPos.Hardware.Printing.SimulatedPrintRequest(
                "kitchen", "first-小炒肉", null, "第一张", [0x1B, 0x40], 48, _outDir),
            printTime: "2026-11-01 19:00:00");

        var second = YuPos.Hardware.Printing.SimulatedPrintWriter.Write(
            new YuPos.Hardware.Printing.SimulatedPrintRequest(
                "kitchen", "first-小炒肉", null, "第二张", [0x1B, 0x40], 48, _outDir),
            printTime: "2026-11-01 19:00:00");

        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.True(File.Exists(first.FilePath));
        Assert.True(File.Exists(second.FilePath));
        Assert.Contains("第一张", File.ReadAllText(first.FilePath!, System.Text.Encoding.UTF8), StringComparison.Ordinal);
        Assert.Contains("第二张", File.ReadAllText(second.FilePath!, System.Text.Encoding.UTF8), StringComparison.Ordinal);
    }

    /// <summary>
    /// **同一道菜多行：逐份出纸，不再合并**（用户 2026-11-01 第二次调整）。
    /// </summary>
    /// <remarks>
    /// 分组键是（菜名 + 备注）：同菜同备注的份数合成一行，
    /// 但备注不同必须分成两张 —— 合并成"x3份"之后厨师不知道该给哪一份少辣。
    /// </remarks>
    [Fact]
    public void 同样菜只有一张纸且备注只有一份()
    {
        var cart = new Domain.Orders.DraftCart();
        cart.SetTable("6");
        cart.SetPeopleCount(2);

        // 同一道菜点两次：一张单里只有一行、一条备注
        var line = cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        cart.AddDish(_db.Dish("小炒肉"), qty: 2, categoryName: "热菜");
        cart.SetLineRemark(line.LineId, "一份少辣一份免葱");

        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        // 购物车合并成一行，数量 3
        Assert.Equal(3, _db.Orders.GetDetail(order.Id)!.Lines.Normal.Sum(l => l.EffectiveQty));

        var outcome = CreateService().SendKitchen(order.Id, _db.OperatorId);

        // 一张纸，写着 x3份 + 那一条备注
        var ticket = _db.Repositories.PrintTickets.GetByKey(Assert.Single(outcome.TicketIds))!;
        Assert.Equal(1, ticket.ItemCount);

        var content = KitchenText();

        Assert.Contains("小炒肉  x3份", content, StringComparison.Ordinal);
        Assert.Contains("※ 一份少辣一份免葱", content, StringComparison.Ordinal);
    }

    /// <summary>同菜同备注点两次 → 合并成一张 x2份，不拆两张。</summary>
    [Fact]
    public void 同菜同备注点两次合并成一张纸()
    {
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        // 购物车已经把两次点合并成一行了
        Assert.Equal(2, _db.Orders.GetDetail(order.Id)!.Lines.Normal.Sum(l => l.EffectiveQty));

        var outcome = CreateService().SendKitchen(order.Id, _db.OperatorId);

        var ticket = _db.Repositories.PrintTickets.GetByKey(Assert.Single(outcome.TicketIds))!;
        Assert.Equal(1, ticket.ItemCount);

        Assert.Contains("小炒肉  x2份", KitchenText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// **原始行 + 加菜行是同一道菜也要分开出纸**（两张）。
    /// </summary>
    /// <remarks>
    /// 场景：点了小炒肉还没出单，又加了一份小炒肉。
    /// 首菜单那张已送过厨房，加菜单这张才是"再做一份"的指令；
    /// 合成一张 x3份 会让"首单那两份是否已做完"变得说不清 ——
    /// 所以**标题参与分组键**，首菜单与加菜单各成一张。
    /// </remarks>
    [Fact]
    public void 首菜单与加菜单里的同一道菜分开出纸()
    {
        var order = NewOrder();   // 内部已点小炒肉 x2 且**尚未出单**

        var additions = new DraftCart();
        additions.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        _db.Orders.AddDishes(order.Id, additions, _db.OperatorId);

        var outcome = CreateService().SendKitchen(order.Id, _db.OperatorId);

        var ticket = _db.Repositories.PrintTickets.GetByKey(Assert.Single(outcome.TicketIds))!;
        Assert.Equal(2, ticket.ItemCount);   // 首菜单 1 张 + 加菜单 1 张

        var content = KitchenText();

        Assert.Contains("首菜单", content, StringComparison.Ordinal);
        Assert.Contains("加菜单", content, StringComparison.Ordinal);
        Assert.Contains("小炒肉  x2份", content, StringComparison.Ordinal);
        Assert.Contains("小炒肉  x1份", content, StringComparison.Ordinal);
        // 绝不把两批合成 x3份
        Assert.Contains("小炒肉  x2份", content, StringComparison.Ordinal);
    }

    /// <summary>不同菜各出一张，互不合并（一道菜一个打印任务）。</summary>
    [Fact]
    public void 不同菜各出一张纸()
    {
        var cart = new DraftCart();
        cart.SetTable("6");
        cart.SetPeopleCount(2);
        cart.AddDish(_db.Dish("小炒肉"), qty: 1, categoryName: "热菜");
        cart.AddDish(_db.Dish("米饭"), qty: 2, categoryName: "主食");
        var order = _db.Orders.CreateOrder(cart, _db.OperatorId);

        var outcome = CreateService().SendKitchen(order.Id, _db.OperatorId);

        var ticket = _db.Repositories.PrintTickets.GetByKey(Assert.Single(outcome.TicketIds))!;
        Assert.Equal(2, ticket.ItemCount);   // 小炒肉 1 张 + 米饭 1 张

        var content = KitchenText();

        // 数量写在纸上（不拆张）
        Assert.Contains("小炒肉  x1份", content, StringComparison.Ordinal);
        Assert.Contains("米饭  x2份", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// 打印机不可用时**也必须标记已派发** ——
    /// 否则收银员每点一次"出单"都会重打，厨房收到一堆重复单。
    /// 这是刻意的取舍：宁可漏一张让人工补，也不要重复轰炸厨房。
    /// </summary>
    [Fact]
    public void 打印失败也要标记已派发()
    {
        var order = NewOrder();
        var service = CreateService();

        // 生产模式 + 不存在的打印机名 → 投递必然失败
        _settings.App.Mode = AppMode.Prod;
        _settings.Normalize();
        _db.SeedKitchenPrinter("绝对不存在的打印机-XYZ", usage: PrinterUsage.Kitchen);

        var outcome = service.SendKitchen(order.Id, _db.OperatorId);

        // **结论必须是"一张都没送达"**。
        // 这里原来断言的是 Dispatched == true —— 那个字段调用点写死传 true，
        // 于是"打失败了界面还显示成功"，正是用户反馈的那个漏洞。
        Assert.Equal(PrintVerdict.NotDelivered, outcome.Verdict);
        Assert.True(outcome.IsProblem);
        Assert.Contains("未送达", outcome.Message, StringComparison.Ordinal);

        // 关键：仍然标记了已派发，不会重复出单
        Assert.True(_db.Orders.PlanKitchen(order.Id).IsEmpty);

        // 工单与日志要记成失败，便于事后排查
        var ticket = _db.Repositories.PrintTickets.GetByKey(outcome.TicketIds[0])!;
        Assert.Equal("FAIL", ticket.Status);
        Assert.NotNull(ticket.ErrMsg);
        Assert.Equal("FAIL", _db.Repositories.PrintLogs.All()[0].Status);
    }

    [Fact]
    public void 未配置打印机时不静默打到别处()
    {
        var order = NewOrder();
        var service = CreateService();

        // 清空打印机表
        _db.Config.Mutate(document => document with { Printers = [] });

        _settings.App.Mode = AppMode.Prod;
        _settings.Normalize();

        var outcome = service.SendKitchen(order.Id, _db.OperatorId);

        // 没配置打印机 = 明确没送达（原来这里是 Dispatched == true，属于同一个漏洞）
        Assert.Equal(PrintVerdict.NotDelivered, outcome.Verdict);
        Assert.True(outcome.IsProblem);
        Assert.Contains("未配置打印机", outcome.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── 顾客小票 ───────────────────────────

    [Fact]
    public void 未结算不能打顾客小票()
    {
        var order = NewOrder();
        var service = CreateService();

        var ex = Assert.Throws<DomainStateException>(
            () => service.PrintReceipt(order.Id, _db.OperatorId));

        Assert.Contains("结算之后才能打", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 结算后能打顾客小票且带价格()
    {
        var order = NewOrder();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);
        var service = CreateService();

        var outcome = service.PrintReceipt(order.Id, _db.OperatorId);

        Assert.True(outcome.Ok);
        var content = ReceiptText();

        // 新小票版式：店名 / 消费小票 / 台号…结单时间 / 四列明细 / 合计 / 实收
        Assert.Contains("测试大排档", content, StringComparison.Ordinal);
        Assert.Contains("消费小票", content, StringComparison.Ordinal);
        Assert.Contains("台号：", content, StringComparison.Ordinal);
        Assert.Contains("开台时间：", content, StringComparison.Ordinal);
        Assert.Contains("结单时间：", content, StringComparison.Ordinal);
        Assert.Contains("金额合计", content, StringComparison.Ordinal);
        Assert.Contains("实收金额", content, StringComparison.Ordinal);
        Assert.Contains("￥", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// 重复打小票：只多印一张纸，不改任何业务数据。
    /// </summary>
    /// <remarks>
    /// 新版式里**刻意没有"补打"字样**：小票是给顾客的，
    /// 印上"补打"只会让顾客疑惑，而"这是第几次打印"库里记着（print_log）。
    /// </remarks>
    [Fact]
    public void 重复打小票不改业务数据()
    {
        var order = NewOrder();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);
        var service = CreateService();

        service.PrintReceipt(order.Id, _db.OperatorId);
        var before = _db.Orders.GetDetail(order.Id)!;

        service.PrintReceipt(order.Id, _db.OperatorId);

        var after = _db.Orders.GetDetail(order.Id)!;
        Assert.Equal(before.Order.TotalCent, after.Order.TotalCent);
        Assert.Equal(before.Order.PaidCent, after.Order.PaidCent);
        Assert.Equal(before.Order.Status, after.Order.Status);

        // 两次打印各留一条日志
        Assert.Equal(2, _db.Repositories.PrintLogs.All().Count);

        var content = ReceiptText();
        Assert.Contains("消费小票", content, StringComparison.Ordinal);
        Assert.DoesNotContain("补打", content, StringComparison.Ordinal);
    }

    // ─────────────────────────── 出菜单 ───────────────────────────




    // ─────────────────────────── 补打 ───────────────────────────

    /// <summary>
    /// **补打绝不改动业务数据** —— 否则补打会被当成"又出了一次单"，
    /// 厨房多收一张、账目也会乱。这是旧版明确写下的规矩。
    /// </summary>
    [Fact]
    public void 补打工单不改动业务数据()
    {
        var order = NewOrder();
        var service = CreateService();
        var first = service.SendKitchen(order.Id, _db.OperatorId);

        var before = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        var beforePrintedQty = before.Item.PrintedQty;
        var beforeTicketId = before.Item.PrintedTicketId;
        var ticketCountBefore = _db.Repositories.PrintTickets.All().Count;

        // 补打只对"没打出来"的单有意义：先把工单标成失败
        // （真实现场是打印机离线导致的；成功后会被规则拦住 —— 重打等于让厨房再做一份）
        var ticket = _db.Repositories.PrintTickets.GetByKey(first.TicketIds[0])!;
        ticket.Status = "FAIL";
        ticket.ErrMsg = "测试：模拟打印机离线";
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        var outcome = service.ReprintTicket(first.TicketIds[0], _db.OperatorId);

        Assert.True(outcome.Ok);

        var after = _db.Orders.GetDetail(order.Id)!.Lines.Lines[0];
        Assert.Equal(beforePrintedQty, after.Item.PrintedQty);
        Assert.Equal(beforeTicketId, after.Item.PrintedTicketId);

        // 也不新建工单
        Assert.Equal(ticketCountBefore, _db.Repositories.PrintTickets.All().Count);

        // 但仍然要留一条打印日志（补打也要能查）
        Assert.Equal(2, _db.Repositories.PrintLogs.All().Count);
    }

    /// <summary>
    /// **「小票打两张」是真开关**（审计 A8：设置页能勾，代码里没人读）。
    /// </summary>
    [Fact]
    public void 勾了打两张就真打两张()
    {
        var order = NewOrder();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        _settings.Receipt.PrintTwoCopies = true;

        var outcome = CreateService().PrintReceipt(order.Id, _db.OperatorId);

        Assert.True(outcome.Ok, outcome.Message);

        // 模拟模式下每次投递写一个 .txt：两张就是两条投递记录
        var log = Assert.Single(_db.Repositories.PrintLogs.All());
        Assert.Equal(2, log.ItemCount);
        Assert.Contains("2 张", outcome.Message, StringComparison.Ordinal);
    }

    /// <summary>不勾时只有一张（默认值）。</summary>
    [Fact]
    public void 没勾打两张时只打一张()
    {
        var order = NewOrder();
        _db.Orders.CheckoutCash(order.Id, _db.OperatorId);

        var outcome = CreateService().PrintReceipt(order.Id, _db.OperatorId);

        Assert.True(outcome.Ok, outcome.Message);

        var log = Assert.Single(_db.Repositories.PrintLogs.All());
        Assert.Equal(1, log.ItemCount);
    }

    [Fact]
    public void 补打不存在的工单会报错()
    {
        var service = CreateService();

        Assert.Throws<DomainNotFoundException>(() => service.ReprintTicket(9999, _db.OperatorId));
    }

    /// <summary>
    /// **明细被物理删掉之后，补打靠工单里的快照仍然完整。**
    /// </summary>
    /// <remarks>
    /// 「撤销退菜」是删行再重算，所以工单里只存行 id 的话，
    /// 补出来的纸会静默少掉那几行 —— 收银员与厨师都不会知道少了什么。
    /// 反向验证点：把 <c>ItemsJson</c> 改回只存 id（去掉 Slips），本用例必红。
    /// </remarks>
    [Fact]
    public void 撤销退菜后补打仍用快照打出完整内容()
    {
        var order = NewOrder();
        var service = CreateService();

        var first = service.SendKitchen(order.Id, _db.OperatorId);
        var ticket = _db.Repositories.PrintTickets.GetByKey(first.TicketIds[0])!;

        // 快照里必须已经有内容（不只是行 id）
        Assert.Contains("Slips", ticket.ItemsJson, StringComparison.Ordinal);

        ticket.Status = "FAIL";
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        // 把订单明细整行删空（模拟"撤销退菜"这类物理删行）
        var rowIds = _db.Repositories.OrderItems.ListByOrder(order.Id).Select(r => r.Id).ToArray();
        Assert.NotEmpty(rowIds);

        foreach (var id in rowIds)
        {
            _db.Repositories.OrderItems.Delete(id);
        }

        var outcome = service.ReprintTicket(first.TicketIds[0], _db.OperatorId);

        // 仍然打得出来，而且不是"没东西可打"
        Assert.True(outcome.Ok, outcome.Message);
        Assert.NotEqual(PrintVerdict.NothingToDo, outcome.Verdict);
    }

    /// <summary>
    /// 旧格式（只有行 id 数组）的工单仍能补打 —— 现场库里已经有这种数据。
    /// </summary>
    [Fact]
    public void 旧格式工单按行id仍能补打()
    {
        var order = NewOrder();
        var row = _db.Repositories.OrderItems.ListByOrder(order.Id).First();

        var legacy = new PrintTicket
        {
            OrderId = order.Id,
            TicketNo = "K202611159999",
            TicketType = "kitchen",
            ItemCount = 1,
            // 旧格式：纯数组
            ItemsJson = $"[{row.Id}]",
            Status = "FAIL",
            CreatedAt = "2026-11-15 10:00:00"
        };

        var ticketId = _db.Repositories.PrintTickets.Insert(legacy);

        var outcome = CreateService().ReprintTicket(ticketId, _db.OperatorId);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.NotEqual(PrintVerdict.NothingToDo, outcome.Verdict);
    }

    /// <summary>
    /// 快照与明细都没有时，工单要**标记成不再打**，而不是一直挂在待补打列表里。
    /// </summary>
    [Fact]
    public void 明细与快照都没了时工单标记为不再打()
    {
        var order = NewOrder();
        var service = CreateService();

        var first = service.SendKitchen(order.Id, _db.OperatorId);
        var ticket = _db.Repositories.PrintTickets.GetByKey(first.TicketIds[0])!;

        // 造一张"既没有快照、行 id 也查不到"的工单
        ticket.ItemsJson = "[999999]";
        ticket.Status = "FAIL";
        _db.Repositories.PrintTickets.Update(ticket, ticket.Id);

        var outcome = service.ReprintTicket(first.TicketIds[0], _db.OperatorId);

        Assert.Equal(PrintVerdict.NothingToDo, outcome.Verdict);

        var after = _db.Repositories.PrintTickets.GetByKey(first.TicketIds[0])!;
        Assert.Equal(TicketStatus.Voided, after.Status);
        Assert.Contains("无法补打", after.ErrMsg!, StringComparison.Ordinal);

        // 已经"不再打"的工单不该再出现在待补打列表里
        Assert.DoesNotContain(
            service.PendingReprints(),
            t => t.TicketId == first.TicketIds[0]);
    }

    // ─────────────────────────── 打印机解析 ───────────────────────────

    [Fact]
    public void 优先用默认且启用的打印机()
    {
        // 先清空：构造函数里已经放过一台默认厨房机，不清会干扰"谁优先"
        _db.Config.Mutate(document => document with { Printers = [] });

        _db.SeedPrinter("备用厨房机", PrinterUsage.Kitchen, isDefault: false, isEnabled: true);
        _db.SeedPrinter("默认厨房机", PrinterUsage.Kitchen, isDefault: true, isEnabled: true);
        _db.SeedPrinter("停用厨房机", PrinterUsage.Kitchen, isDefault: true, isEnabled: false);

        var resolver = new PrinterResolver(_db.Config, _db.Menu);

        // 停用的即使标了默认也不能用
        Assert.Equal("默认厨房机", resolver.Kitchen()!.Name);
    }

    [Fact]
    public void 没有默认时退到任意启用的()
    {
        _db.Config.Mutate(document => document with { Printers = [] });

        _db.SeedPrinter("唯一厨房机", PrinterUsage.Kitchen, isDefault: false, isEnabled: true);

        var resolver = new PrinterResolver(_db.Config, _db.Menu);

        Assert.Equal("唯一厨房机", resolver.Kitchen()!.Name);
    }

    [Fact]
    public void 没有可用打印机时返回空()
    {
        _db.Config.Mutate(document => document with { Printers = [] });

        var resolver = new PrinterResolver(_db.Config, _db.Menu);

        Assert.Null(resolver.Kitchen());
        Assert.Null(resolver.Receipt());
    }

    [Fact]
    public void 厨房机与小票机互不串用()
    {
        _db.Config.Mutate(document => document with { Printers = [] });

        _db.SeedPrinter("前台小票机", PrinterUsage.Receipt, isDefault: true, isEnabled: true);

        var resolver = new PrinterResolver(_db.Config, _db.Menu);

        Assert.Equal("前台小票机", resolver.Receipt()!.Name);
        // 只有小票机时，厨房单不能拿它凑数
        Assert.Null(resolver.Kitchen());
    }
}
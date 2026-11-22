using System.Text.Json;
using YuPos.Application.Common;
using YuPos.Application.Orders;
using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Application.Printing;

/// <summary>
/// 一次打印的结论（**三档，不是"成功/失败"两档**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要分这么细</b>：原来只有一个 <c>bool Dispatched</c>，而且调用点写死传 true，
/// 于是"小票没打出来"在界面上显示成"顾客小票已出"、
/// "补打失败"被数成"补打成功"。用户反馈的正是这个 ——
/// <b>程序说打完了，其实没打，而且看不出来</b>。
/// </para>
/// <list type="bullet">
///   <item><b>NothingToDo</b>：没有要打的纸（已经出过单 / 只有退菜）。不是错误，但也不是成功。</item>
///   <item><b>AllDelivered</b>：每一张都有送达证据 —— <b>唯一算成功的一档</b>。</item>
///   <item><b>PartlyDelivered</b>：打出了一部分，还缺几张。</item>
///   <item><b>NotDelivered</b>：一张都没出来。</item>
/// </list>
/// </remarks>
public enum PrintVerdict
{
    /// <summary>没有需要打印的内容</summary>
    NothingToDo,

    /// <summary>全部送达（有证据）</summary>
    AllDelivered,

    /// <summary>只送达了一部分</summary>
    PartlyDelivered,

    /// <summary>一张都没送达</summary>
    NotDelivered
}

/// <summary>一次打印的结果。</summary>
/// <param name="JobType">单据类型（receipt / kitchen）</param>
/// <param name="Verdict">结论，见 <see cref="PrintVerdict"/></param>
/// <param name="Message">给收银员看的说明</param>
/// <param name="TicketIds">新建的工单 id（厨房单才有）</param>
/// <param name="Files">模拟模式下写出的文件</param>
public sealed record PrintOutcome(
    string JobType,
    PrintVerdict Verdict,
    string Message,
    IReadOnlyList<long> TicketIds,
    IReadOnlyList<string> Files)
{
    /// <summary>是否**全部**送达（"算成功"只有这一种；补打计数用它）</summary>
    public bool Ok => Verdict == PrintVerdict.AllDelivered;

    /// <summary>
    /// 是否要标红给人看（部分失败 / 全失败）。
    /// </summary>
    /// <remarks>
    /// 刻意<b>不含</b> <see cref="PrintVerdict.NothingToDo"/>：
    /// "没有需要出的菜"是一种正常提示，标红会让人以为坏了。
    /// </remarks>
    public bool IsProblem => Verdict is PrintVerdict.PartlyDelivered or PrintVerdict.NotDelivered;

    /// <summary>
    /// 按"确认张数 / 已提交未确认张数 / 总张数"归出结论。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 收在一处，免得三个方法各写一遍三目运算符 ——
    /// 那正是原来"每个方法都在返回处写死 <c>true</c>"的土壤。
    /// 公开成静态方法是为了能在没有真打印机的情况下直接验算。
    /// </para>
    /// <para>
    /// <b>"已提交未确认"不进 <see cref="PrintVerdict.AllDelivered"/></b>：
    /// 后台收下字节不等于纸出来了，这一条是整件事的核心。
    /// </para>
    /// </remarks>
    public static PrintVerdict VerdictOf(int confirmed, int submitted, int total) =>
        total <= 0 ? PrintVerdict.NothingToDo
        : confirmed >= total ? PrintVerdict.AllDelivered
        : confirmed + submitted <= 0 ? PrintVerdict.NotDelivered
        : PrintVerdict.PartlyDelivered;

    public static PrintOutcome Nothing(string jobType, string message) =>
        new(jobType, PrintVerdict.NothingToDo, message, [], []);
}

/// <summary>
/// 一张没打出来的厨房工单（待补打列表的一行）。
/// </summary>
/// <param name="TicketId">工单 id（补打按它来）</param>
/// <param name="TicketNo">工单号（给人回查用）</param>
/// <param name="OrderId">订单 id</param>
/// <param name="OrderNo">单号</param>
/// <param name="TableText">桌台（打包单是"打包"）</param>
/// <param name="ItemCount">这张单有几张纸</param>
/// <param name="PrinterName">当时投给哪台打印机</param>
/// <param name="Error">失败原因（给排障用，例如"打印机名不存在"）</param>
/// <param name="CreatedAt">什么时候出的这张单</param>
/// <param name="Status">工单状态（FAIL 肯定没出来；UNCONFIRMED 提交了但没确认）</param>
public sealed record FailedPrintJob(
    long TicketId,
    string TicketNo,
    long OrderId,
    string OrderNo,
    string TableText,
    long ItemCount,
    string PrinterName,
    string Error,
    string CreatedAt,
    string Status = TicketStatus.Fail)
{
    /// <summary>
    /// 是不是"已提交、还没确认"（而不是明确失败）。
    /// </summary>
    /// <remarks>
    /// <b>两者要分开说</b>：未确认意味着"纸可能已经出来了，只是当时没等到证据"，
    /// 界面上说成"打印失败"会让人去补打一张 —— 结果厨房收到两张同样的单。
    /// </remarks>
    public bool IsUnconfirmed => string.Equals(Status, TicketStatus.Unconfirmed, StringComparison.Ordinal);
}

/// <summary>
/// 与打印后台核对一次的结果。
/// </summary>
/// <param name="Checked">这次核对的工单数</param>
/// <param name="Promoted">被改成"已打印"的工单数</param>
/// <param name="StillPrinting">还在队列里、继续等的工单数</param>
/// <param name="Failed">作业带错误位、确认没打出来的工单数</param>
/// <param name="Unknown">查不动（权限/RPC）的工单数 —— 状态未改</param>
public sealed record SpoolSyncResult(
    int Checked,
    int Promoted,
    int StillPrinting,
    int Failed,
    int Unknown)
{
    /// <summary>一句话汇报（界面上直接用）</summary>
    public string Text => Checked == 0
        ? "没有需要核对的工单"
        : $"核对了 {Checked} 张：确认出纸 {Promoted}·仍在排队 {StillPrinting}·确认失败 {Failed}·查不动 {Unknown}";
}

/// <summary>
/// 打印编排：渲染单据 → 投递 → 记工单与日志。
///
/// <para><b>两类纸，各走各的</b>：</para>
/// <list type="bullet">
///   <item><b>厨房单</b>（80mm，刀片机）：<b>一道菜一张纸</b>，每张末尾切一刀。
///     标题区分首菜单 / 加菜单 / 退菜单 —— 厨师靠它判断是正常做、插单还是停做。</item>
///   <item><b>消费小票</b>（58mm）：结算后自动打给顾客；收银页也能手动补打。</item>
/// </list>
///
/// <para>
/// <b>已经取消的东西</b>：给客人/前台看的「出菜单」「加菜单」。
/// 用户明确不需要，留着只是多一套要维护的模板。
/// </para>
///
/// <para><b>三条不能破的规矩</b>（都来自踩过的坑）：</para>
/// <list type="number">
///   <item><b>先投递，再标记"已派发"</b>。反过来一旦卡纸，这张单就永久消失了。</item>
///   <item><b>补打绝不改动业务数据</b>。不回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，
///     也不新建工单（新建会让"出过几次单"查不清）。</item>
///   <item><b>打印失败也要标记已派发</b>：否则收银员每点一次都会重打，
///     厨房被重复单轰炸。宁可漏一张让人工补。</item>
/// </list>
/// </summary>
public sealed class PrintService
{
    private const string JobReceipt = "receipt";
    private const string JobKitchen = "kitchen";

    // 状态值统一定义在 Domain（打印队列页与服务共用，避免各写一份字符串）
    private const string TicketStatusPending = TicketStatus.Pending;
    private const string TicketStatusSuccess = TicketStatus.Success;
    private const string TicketStatusFail = TicketStatus.Fail;

    /// <summary>一批投递总共允许多久去"确认出纸"（不是每张各算）</summary>
    private const long BatchVerifyBudgetMs = 3000;

    /// <summary>剩余预算低于这个数就不再等确认（等也等不到结论，只是白卡界面）</summary>
    private const long MinimumVerifyBudgetMs = 200;

    private readonly Repositories _repos;
    private readonly OrderService _orders;
    private readonly PrintDispatcher _dispatcher;
    private readonly PrinterResolver _printers;
    private readonly AppSettings _settings;
    private readonly Func<DateTime> _now;
    private readonly CriticalSink? _sink;

    /// <summary>事后复核打印作业的探针（生产传 <c>RawPrinter.Probe</c>，测试可换假的）</summary>
    private readonly Func<string, uint, SpoolRecheck> _probe;

    /// <summary>正在补打的工单（防双击 / 防两个入口同时打同一张）</summary>
    private readonly Lock _reprintingGate = new();

    private readonly HashSet<long> _reprinting = [];

    public PrintService(
        Repositories repositories,
        OrderService orders,
        PrintDispatcher dispatcher,
        AppSettings settings,
        MenuCatalog menu,
        AppConfigStore config,
        Func<DateTime>? now = null,
        CriticalSink? sink = null,
        Func<string, uint, SpoolRecheck>? probe = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _now = now ?? (() => AppTime.Now);
        _sink = sink;
        _probe = probe ?? RawPrinter.Probe;
        _printers = new PrinterResolver(
            config ?? throw new ArgumentNullException(nameof(config)),
            menu ?? throw new ArgumentNullException(nameof(menu)));
    }

    /// <summary>打印机解析（设置页与收银页展示用）</summary>
    public PrinterResolver Printers => _printers;

    // ─────────────────────────── 厨房单 ───────────────────────────

    /// <summary>
    /// 出单到厨房：把"尚未派发"的菜**一道一张**打出来。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 首单行打成「首菜单」，加菜行打成「加菜单」，各成一张纸。
    /// <b>同一道菜若同时出现在首菜单与加菜单里，会出两张纸</b>
    /// （用户明确要求区分：厨师可能首单那份已经做好了）。
    /// </para>
    /// <para>
    /// <b>每张纸各自是一个打印任务</b>（用户要求"把每一样菜分别放在不同的打印任务里"）：
    /// 80mm 机每完成一个任务切一刀，所以不需要我们在数据里写切线。
    /// 失败也不中断后面的菜 —— 一张纸没出来不该让其他菜也出不来。
    /// </para>
    /// </remarks>
    public PrintOutcome SendKitchen(long orderId, long operatorId)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        var plan = KitchenTicketPlanner.Plan(detail.Lines);
        if (plan.IsEmpty)
        {
            return PrintOutcome.Nothing(JobKitchen, "没有需要出单的菜（可能已经出过单了）");
        }

        var slips = BuildSlips(detail, plan);

        if (slips.Count == 0)
        {
            // 只有退菜待处理：退菜不出纸（店家自己去厨房把那张纸拿走），
            // 但仍要把这些行标记掉，否则"待出单"会一直挂着。
            _orders.MarkKitchenDispatched(orderId, plan.RowIds, null);
            return PrintOutcome.Nothing(JobKitchen, "只有退菜，不需要出纸（请到厨房把原来的单拿走）");
        }

        var printer = ResolveKitchenPrinter(plan);
        var cols = KitchenColumns(printer);

        var ticketId = CreateTicket(
            orderId,
            KindOf(plan),
            plan.RowIds,
            slips,
            slips.Count,
            printer,
            cols,
            operatorId,
            TicketPrintMode.Auto);

        // 一道菜一个打印任务：逐个投递，单个失败不影响其余的菜
        var files = new List<string>();
        var failures = new List<string>();

        // **三种结局分开数**：确认出纸 / 已提交未确认 / 明确失败。
        // 原来只有一个 "失败张数"，于是"后台收下了但纸没出来"被算成成功。
        var confirmed = 0;
        var submitted = 0;

        // **把每张纸的作业号攒起来**：打印机预热慢时这里只能得出"已提交未确认"，
        // 过几秒要靠这些作业号回打印后台问"还在不在"（见 SyncSpoolerStatuses）。
        // 没有作业号，那个"未确认"就会永远挂着 —— 而纸其实已经出来了。
        var jobIds = new List<uint>();

        // 整批共用一份"确认预算"（见 VerifyFor）：打印机离线时不至于每张各卡 2 秒
        var deadline = Environment.TickCount64 + BatchVerifyBudgetMs;

        foreach (var slip in slips)
        {
            var text = KitchenSlipTemplate.RenderText(slip, cols, _settings.Kitchen.PrintRemark);
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, cols, _settings.Kitchen.PrintRemark, printer?.CutMode);

            // 标签带上"首菜单/加菜单"，诊断文件名就成了 kitchen-first-小炒肉 / kitchen-add-小炒肉。
            // 同一样菜在首菜单与加菜单里各一张时，光看文件名也能分清是哪一张
            var one = Dispatch(JobKitchen, printer, buffer, text, SlipLabel(slip), cols, files, VerifyFor(deadline));

            if (one.JobId is { } id)
            {
                jobIds.Add(id);
            }

            switch (one.Delivery)
            {
                case PrintDelivery.Confirmed:
                    confirmed++;
                    break;

                case PrintDelivery.Spooled:
                    submitted++;
                    break;

                default:
                    failures.Add($"{slip.DishName}（{one.Message}）");
                    break;
            }
        }

        var failuresText = string.Join("；", failures);
        var verdict = PrintOutcome.VerdictOf(confirmed, submitted, slips.Count);
        var message = Describe(confirmed, submitted, slips.Count, failuresText);

        // **先标记已派发，再写工单状态，最后落日志**。
        // 顺序不能反：标记是唯一影响"下次还会不会重出这张"的一步。
        // 原来先写日志、后标记，于是写日志失败（磁盘满 / print_log 的 CHECK 撞约束）
        // 就会留下"纸已经出来了、但明细还是待出单"的状态 —— 收银员再点一次就重复出纸。
        _orders.MarkKitchenDispatched(orderId, plan.RowIds, ticketId);

        UpdateTicketStatus(ticketId, TicketStatusOf(confirmed, submitted, slips.Count), message, jobIds);

        // 日志是旁路：写不进去也要把结论带回界面并上报，不许反过来打断主流程
        TryRecordLog(orderId, JobKitchen, printer, cols, slips.Count, verdict, message, operatorId);

        var kinds = string.Join("、", slips.Select(s => s.Kind).Distinct(StringComparer.Ordinal));

        _sink.Report(
            Steps.PrintKitchen,
            VerdictToStep(verdict),
            $"{message}（{kinds}）",
            orderId,
            detail.Order.OrderNo,
            failures.Count == 0 ? null : failuresText,
            _now);

        // 出单结束顺手核对一次：上一批"已提交未确认"的纸很可能正好在这时候出来
        SyncQuietly();

        return new PrintOutcome(
            JobKitchen,
            verdict,
            $"{message}（{kinds}）",
            [ticketId],
            files);
    }

    /// <summary>
    /// 顺手核对一次打印后台；任何异常都吞掉。
    /// </summary>
    /// <remarks>
    /// 核对是旁路：查不动（权限/RPC）或本机没打印机时，绝不能让一次已经完成的出单失败。
    /// 真正的"要不要继续查"由界面上的计时器决定，这里只是尽量早地清掉"未确认"。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打印后台核对是旁路动作：失败只能下次再查，不能让已完成的出单失败。")]
    private void SyncQuietly()
    {
        try
        {
            SyncSpoolerStatuses();
        }
        catch (Exception)
        {
            // 见注释
        }
    }

    /// <summary>
    /// 把出单计划摊成**一道菜一张纸**（同一样菜的数量合成一行）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>分组键是（标题 + 菜名），备注不参与</b>（用户 2026-11-01 定稿）：
    /// </para>
    /// <list type="bullet">
    ///   <item><b>同一样菜一张纸</b>：点两次小炒肉合成一张 <c>x2份</c> ——
    ///     一道菜做一次，拆开反而让人以为要做两次；</item>
    ///   <item><b>备注只有一份</b>：一份少辣一份免葱这类要求，
    ///     由店家在那一条备注里写清楚（"一份少辣一份免葱"），
    ///     程序不拆行也不拆纸；</item>
    ///   <item><b>首菜单与加菜单分开</b>：小炒肉已出过首菜单、后来又加一份，
    ///     加菜单那张是"再做一份"的指令；合成 x3 会让
    ///     "首单那份是否已做完"变得说不清。</item>
    /// </list>
    /// <para>
    /// <b>退菜不出纸</b>：客人退掉的菜由店家自己到厨房把那张纸拿走 ——
    /// 纸已经在厨师手上了，再补一张"退菜单"反而容易和正常单混在一起。
    /// 所以退菜行只做留痕与账目，不进厨房单。
    /// </para>
    /// </remarks>
    private static List<KitchenSlip> BuildSlips(OrderDetail detail, KitchenTicketPlan plan)
    {
        var table = TableNumber.Display(detail.Order.TableNo);
        var slips = new List<KitchenSlip>(plan.Normal.Count + plan.Additions.Count);

        // （标题 + 菜名）→ 已合并到 slips 的第几张
        var mergedAt = new Dictionary<string, int>(StringComparer.Ordinal);

        void Merge(string kind, OrderLine line)
        {
            // 数量 ≤ 0 的行不该走到这里（计划层已过滤），真到了就跳过：
            // 原来这里是 Math.Max(1, …)，会把"已退光"的行打成 ×1 —— 厨房多做一份
            var qty = line.EffectiveQty;

            if (qty <= 0)
            {
                return;
            }

            var key = $"{kind}\u0000{line.DishName}";

            if (mergedAt.TryGetValue(key, out var at))
            {
                var existing = slips[at];
                slips[at] = existing with
                {
                    Qty = existing.Qty + qty,
                    // 合并进来的行若带备注而原来没有，补上；已有备注不覆盖
                    Remark = string.IsNullOrWhiteSpace(existing.Remark) ? line.Remark : existing.Remark
                };
                return;
            }

            mergedAt[key] = slips.Count;
            slips.Add(new KitchenSlip(kind, table, line.DishName, qty, line.Unit, line.Remark));
        }

        // 顺序按"首单 → 加菜"：厨师先做正菜，再看插单
        foreach (var line in plan.Normal)
        {
            Merge(KitchenSlipKind.First, line);
        }

        foreach (var line in plan.Additions)
        {
            Merge(KitchenSlipKind.Added, line);
        }

        // 退菜行**不出纸**：店家自己到厨房把那张纸拿走（见方法注释）
        return slips;
    }

    /// <summary>
    /// 厨房单的文件/任务标签：<c>first-小炒肉</c> / <c>add-小炒肉</c>。
    /// </summary>
    /// <remarks>
    /// 用户要求"文件命名 kitchen 后面加上 add 方便诊断"。
    /// 同一样菜在首菜单与加菜单里会各出一张，光靠菜名分不清是哪一张，
    /// 所以把标题也编进标签里。
    /// </remarks>
    private static string SlipLabel(KitchenSlip slip) =>
        slip.Kind == KitchenSlipKind.Added ? $"add-{slip.DishName}" : $"first-{slip.DishName}";

    /// <summary>整批工单的类型：混批时按"首单优先"记，仅用于回溯</summary>
    private static string KindOf(KitchenTicketPlan plan) =>
        plan.Normal.Count > 0 ? ItemChangeType.Normal
        : plan.Additions.Count > 0 ? ItemChangeType.Add
        : ItemChangeType.Void;

    /// <summary>80mm 是厨房机的默认纸宽；登记了打印机就按登记的来</summary>
    private static int KitchenColumns(Printer? printer) =>
        (int)(printer?.PaperCols ?? KitchenSlipTemplate.DefaultCols);

    private Printer? ResolveKitchenPrinter(KitchenTicketPlan plan)
    {
        // 同一批里可能有多个分类，用第一道菜的绑定做代表 ——
        // 一次投递只能进一台机器，按分类拆单属于后续增强
        var categoryId = plan.Normal.Concat(plan.Additions).Concat(plan.Voids)
            .Select(l => l.Item.CategoryId)
            .FirstOrDefault(id => id is not null);

        return _printers.Resolve(PrinterUsage.Kitchen, categoryId) ?? _printers.Kitchen();
    }

    // ─────────────────────────── 消费小票 ───────────────────────────

    /// <summary>
    /// 打消费小票。**只允许已结算的订单**（它是结算凭证，给顾客带走的）。
    /// </summary>
    public PrintOutcome PrintReceipt(long orderId, long operatorId)
    {
        var detail = _orders.GetDetail(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        if (string.Equals(detail.Order.Status, OrderStatus.Pending, StringComparison.Ordinal) ||
            string.Equals(detail.Order.Status, OrderStatus.Cancelled, StringComparison.Ordinal))
        {
            throw new DomainStateException(
                $"订单当前是「{OrderStateMachine.TextOf(detail.Order.Status)}」，结算之后才能打消费小票");
        }

        var printer = _printers.Receipt();
        var cols = (int)(printer?.PaperCols ?? _settings.Receipt.PaperCols);

        var data = new ReceiptPrintData(
            ShopName: _settings.App.ShopName,
            ShopPhone: _settings.App.ShopPhone,
            PaperCols: cols,
            Order: detail.Order,
            Items: detail.Lines.Effective,
            PaidCent: detail.Order.PaidCent,
            Footer: _settings.Receipt.Footer,
            // 抬头第二行（消费小票 / 结账单 / 预结单）：设置里能改，
            // 原来模板里写死"消费小票"，那个设置项改了没有任何效果
            Title: _settings.Receipt.Title);

        var text = ReceiptTemplate.RenderText(data);
        var buffer = ReceiptTemplate.BuildBuffer(data);

        var files = new List<string>();

        // **「打两张」原来是个哑开关**：设置页能勾，代码里没人读。
        // 店家勾它是为了"一张给顾客、一张留底"，结果只出一张。
        // 两张各自投递、合并结论：任一张没确认，结论就不能说"全部送达"。
        var copies = _settings.Receipt.PrintTwoCopies ? 2 : 1;
        var confirmedCopies = 0;
        var spooledCopies = 0;
        PrintDelivery lastDelivery = PrintDelivery.Failed;
        var lastMessage = string.Empty;

        for (var i = 0; i < copies; i++)
        {
            var one = Dispatch(
                JobReceipt,
                printer,
                buffer,
                text,
                copies > 1 ? $"copy{i + 1}" : null,
                cols,
                files);

            lastDelivery = one.Delivery;
            lastMessage = one.Message;

            switch (one.Delivery)
            {
                case PrintDelivery.Confirmed:
                    confirmedCopies++;
                    break;

                case PrintDelivery.Spooled:
                    spooledCopies++;
                    break;
            }
        }

        var verdict = PrintOutcome.VerdictOf(confirmedCopies, spooledCopies, copies);

        var message = verdict switch
        {
            PrintVerdict.AllDelivered => copies > 1 ? $"已打消费小票（{copies} 张）" : "已打消费小票",
            PrintVerdict.PartlyDelivered =>
                $"{copies} 张小票里只有 {confirmedCopies} 张确认出纸：{lastMessage}",
            _ when spooledCopies > 0 => $"小票已提交，但没能确认出纸：{lastMessage}",
            _ => $"小票未送达：{lastMessage}"
        };

        _ = lastDelivery;

        TryRecordLog(orderId, JobReceipt, printer, cols, copies, verdict, message, operatorId);

        _sink.Report(
            Steps.PrintReceipt,
            VerdictToStep(verdict),
            message,
            orderId,
            detail.Order.OrderNo,
            verdict == PrintVerdict.AllDelivered ? null : lastMessage,
            _now);

        return new PrintOutcome(JobReceipt, verdict, message, [], files);
    }

    // ─────────────────────────── 补打 ───────────────────────────

    /// <summary>
    /// 补打一张厨房工单。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>绝不改动业务数据</b>：只按工单里记的明细行重建那几张纸并投递，
    /// 不回写 <c>printed_qty</c> / <c>printed_ticket_id</c>，也不新建工单。
    /// </para>
    /// <para>
    /// <b>这里自己也要挡一道</b>（<see cref="TicketReprintPolicy"/>）：
    /// 首页"待补打"卡片是直接调本方法的，不经过 <c>PrintQueueService.Reprint</c>。
    /// 只在队列页挡，等于"按钮灰了但另一条路照样能走" —— 双击一次就是后厨多做一份菜。
    /// </para>
    /// </remarks>
    /// <exception cref="DomainValidationException">这张单不该重打（已成功 / 正在打 / 已作废）</exception>
    public PrintOutcome ReprintTicket(long ticketId, long operatorId)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 不存在");

        var blocked = TicketReprintPolicy.BlockedReason(ticket);

        if (blocked is not null)
        {
            throw new DomainValidationException(blocked);
        }

        // 同一张工单不许并发补打：投递要阻塞到确认（秒级），
        // 这期间第二次点击已经在消息队列里了，结果就是连着打两张纸。
        lock (_reprintingGate)
        {
            if (!_reprinting.Add(ticketId))
            {
                return PrintOutcome.Nothing(JobKitchen, "这张单正在补打中，请等结果出来");
            }
        }

        try
        {
            return ReprintCore(ticket, operatorId);
        }
        finally
        {
            lock (_reprintingGate)
            {
                _reprinting.Remove(ticketId);
            }
        }
    }

    /// <summary>补打的实际动作（守卫与并发控制在外层）</summary>
    private PrintOutcome ReprintCore(PrintTicket ticket, long operatorId)
    {
        var ticketId = ticket.Id;

        var detail = _orders.GetDetail(ticket.OrderId)
            ?? throw new DomainNotFoundException($"工单 {ticketId} 对应的订单不存在");

        var content = ParseTicketContent(ticket.ItemsJson);

        // **优先用工单里的快照重打**：明细可能已经被删（撤销退菜是物理删行），
        // 靠行 id 现查会让补出来的纸少了那几行，而且没有任何提示
        var table = TableNumber.Display(detail.Order.TableNo);
        var slips = content.Slips.Count > 0
            ? [.. content.Slips]
            : BuildSlipsFromRows(detail, content.Rows, table);

        if (slips.Count == 0)
        {
            // 快照与明细都没了：这张工单永远补不出来。
            // 只返回 Nothing 会让它一直挂在"待补打"里，每次全部重打再失败一次 ——
            // 标记成"不再打"，并说清原因。
            MarkUnprintable(ticket, "明细已从订单删除，且工单里没有内容快照，无法补打");

            return PrintOutcome.Nothing(
                JobKitchen,
                "这张工单的明细已被删除，且没有留下内容快照 —— 已标记为不再打，请核对厨房那张纸");
        }

        // **补打要投回原来那台机器**：工单里记了 PrinterId。
        // 原来固定用"当前默认厨房机"，于是换过默认机（烧烤档 ↔ 热菜档）之后，
        // 补打的纸会出现在另一个出口 —— 而那里可能没人看。
        var printer = OriginalPrinter(ticket) ?? _printers.Kitchen();
        var cols = (int)(ticket.PaperCols ?? KitchenColumns(printer));

        var files = new List<string>();
        var failures = new List<string>();
        var confirmed = 0;
        var submitted = 0;

        var deadline = Environment.TickCount64 + BatchVerifyBudgetMs;

        foreach (var slip in slips)
        {
            var text = KitchenSlipTemplate.RenderText(slip, cols, _settings.Kitchen.PrintRemark);
            var buffer = KitchenSlipTemplate.BuildBuffer(slip, cols, _settings.Kitchen.PrintRemark, printer?.CutMode);
            var one = Dispatch(
                JobKitchen, printer, buffer, text, $"补打 {ticket.TicketNo}", cols, files, VerifyFor(deadline));

            switch (one.Delivery)
            {
                case PrintDelivery.Confirmed:
                    confirmed++;
                    break;

                case PrintDelivery.Spooled:
                    submitted++;
                    break;

                default:
                    failures.Add($"{slip.DishName}（{one.Message}）");
                    break;
            }
        }

        var failuresText = string.Join("；", failures);
        var verdict = PrintOutcome.VerdictOf(confirmed, submitted, slips.Count);

        // 补打成功时沿用"已补打"这个说法（收银员已经认得它）；
        // 没全确认时必须换一种说法，否则又会变成"显示打完了其实没打"
        var message = verdict == PrintVerdict.AllDelivered
            ? $"已补打 {ticket.TicketNo}（{slips.Count} 张，已确认出纸）"
            : $"补打 {ticket.TicketNo}：{Describe(confirmed, submitted, slips.Count, failuresText)}";

        TryRecordLog(ticket.OrderId, JobKitchen, printer, cols, slips.Count, verdict, message, operatorId);

        // 补打**全部确认**后才把原来那张工单记为"最终打出来了"。
        //
        // 语义上说得通：那张单的内容确实到纸上了（只不过是补的）；
        // 而且这样"待补打"列表才会在补完之后干净下来 ——
        // 否则一张已经补过的单会永远挂在那里，久了就没人看了。
        // 过程留痕不受影响：每次投递都写了一行 print_log。
        //
        // 注意：只有"确认"才算 —— 补打时后台收下但没确认，不能把原单标成已出。
        if (verdict == PrintVerdict.AllDelivered)
        {
            UpdateTicketStatus(ticketId, TicketStatusSuccess, string.Empty);
        }

        _sink.Report(
            Steps.PrintReprint,
            VerdictToStep(verdict),
            message,
            ticket.OrderId,
            detail.Order.OrderNo,
            failures.Count == 0 ? null : failuresText,
            _now);

        return new PrintOutcome(JobKitchen, verdict, message, [ticketId], files);
    }

    /// <summary>工单当时记的打印机（停用了也照样能用来补打）；找不到返回 null</summary>
    private Printer? OriginalPrinter(PrintTicket ticket) =>
        ticket.PrinterId is { } id
            ? _printers.All().FirstOrDefault(p => p.Id == id)
            : null;

    /// <summary>
    /// 待补打的厨房工单（打失败、或已提交但没确认，还没补过的）。
    /// </summary>
    /// <param name="since">从什么时候开始找（默认最近 3 天）</param>
    /// <remarks>
    /// <para>
    /// <b>为什么不自动重试</b>（用户 2026-11-01 定稿）：
    /// 打印机离线时挂在那里反复重试，会变成"人不知道、机器在偷偷重试"——
    /// 而厨房那边的真实情况是"纸根本没出来"。
    /// 更要紧的是<b>重试成功之前你并不知道缺了哪张</b>，
    /// 与其让程序猜，不如把"没打出来的单"摆在你面前，由你决定什么时候补。
    /// </para>
    /// <para>
    /// 这里只列<b>厨房工单</b>：小票随时能在订单管理页补打，
    /// 而厨房单关系到"这道菜到底做没做"，才是必须盯住的。
    /// </para>
    /// <para>
    /// 补打成功后原工单会变成 SUCCESS，于是自动从这个列表里消失 ——
    /// 一张已经补过的单永远挂在上面，久了就没人看了。
    /// </para>
    /// </remarks>
    public IReadOnlyList<FailedPrintJob> PendingReprints(TimeSpan? since = null)
    {
        var from = AppTime.ToDbText(_now() - (since ?? TimeSpan.FromDays(3)));

        return
        [
            .. _repos.PrintTickets.All()
                // 打失败的和"已提交但没确认"都要人看：前者肯定缺纸，
                // 后者很可能缺纸 —— 把它们摆出来，人才会去厨房核对
                .Where(t => t.Status is TicketStatusFail or TicketStatus.Unconfirmed)
                .Where(t => string.CompareOrdinal(t.CreatedAt, from) >= 0)
                .OrderByDescending(t => t.Id)
                .Select(t => new FailedPrintJob(
                    t.Id,
                    t.TicketNo,
                    t.OrderId,
                    _repos.Orders.GetByKey(t.OrderId)?.OrderNo ?? $"#{t.OrderId}",
                    TableNumber.Display(_repos.Orders.GetByKey(t.OrderId)?.TableNo),
                    t.ItemCount,
                    t.PrinterName ?? string.Empty,
                    t.ErrMsg ?? string.Empty,
                    t.CreatedAt,
                    t.Status))
        ];
    }

    /// <summary>
    /// 与 Windows 打印后台核对"已提交未确认"的工单 —— 纸出来了就把状态改成成功。
    /// </summary>
    /// <param name="since">只核对这个时间之后创建的工单（默认 24 小时）</param>
    /// <remarks>
    /// <para>
    /// <b>解决的是真实现场问题</b>（店主 2026-11-22）：打印机预热慢，投递后 3 秒内
    /// 作业还在队列里，程序只能报"已提交未确认"，界面就显示成失败；
    /// 过一会儿纸出来了，可那个失败提示一直挂着 —— 因为程序从来没回头再看一眼。
    /// </para>
    /// <para>
    /// <b>判定交给纯函数</b>（<see cref="SpoolJobProbe.Recheck"/>）：
    /// 作业离队 → 打出来了；还在队列 → 继续等；带错误位 → 真失败；
    /// <b>查不动（权限/RPC）→ 什么都不改</b>，绝不能把"查不动"当成"打完了"。
    /// </para>
    /// <para>
    /// <b>不补纸、只改状态</b>：店主定稿"机器不许偷偷重打"，这里只把已经出来的纸
    /// 记成成功，不投递任何东西。
    /// </para>
    /// <para>
    /// 幂等：成功的工单不再查；没有作业号的（模拟打印 / 关掉送达确认）跳过。
    /// </para>
    /// </remarks>
    public SpoolSyncResult SyncSpoolerStatuses(TimeSpan? since = null)
    {
        var from = AppTime.ToDbText(_now() - (since ?? TimeSpan.FromHours(24)));

        var checkedCount = 0;
        var promoted = 0;
        var stillPrinting = 0;
        var failed = 0;
        var unknown = 0;

        var candidates = _repos.PrintTickets.All()
            .Where(t => t.Status is TicketStatus.Unconfirmed or TicketStatus.Fail)
            .Where(t => string.CompareOrdinal(t.CreatedAt, from) >= 0)
            .Where(t => ParseJobIds(t.JobIds).Count > 0)
            .ToArray();

        foreach (var ticket in candidates)
        {
            checkedCount++;

            var verdict = RecheckTicket(ticket);

            switch (verdict)
            {
                case RecheckVerdict.Delivered:
                    PromoteToSuccess(ticket);
                    promoted++;
                    break;

                case RecheckVerdict.Failed:
                    MarkStillFailed(ticket);
                    failed++;
                    break;

                case RecheckVerdict.StillPrinting:
                    stillPrinting++;
                    break;

                default:
                    unknown++;
                    break;
            }
        }

        if (promoted > 0)
        {
            _sink.Report(
                Steps.PrintKitchen,
                StepVerdict.Ok,
                $"与打印后台核对：{promoted} 张纸已确认出来（原来的「未确认」已改正）",
                orderId: null,
                orderNo: null,
                detail: null,
                _now);
        }

        return new SpoolSyncResult(checkedCount, promoted, stillPrinting, failed, unknown);
    }

    /// <summary>
    /// 一张工单的所有作业一起判：有一个没离队就还在打，有一个带错误位就是失败。
    /// </summary>
    /// <remarks>
    /// 顺序：<b>失败优先于仍在打印</b>（缺纸/脱机的作业不会自己好，先说出来人才能去处理），
    /// <b>查不动优先于一切</b>（不知道就不能改状态）。
    /// </remarks>
    private RecheckVerdict RecheckTicket(PrintTicket ticket)
    {
        var jobIds = ParseJobIds(ticket.JobIds);
        var printerName = ticket.PrinterName ?? string.Empty;

        var anyFailed = false;
        var anyStill = false;
        var anyUnknown = false;

        foreach (var jobId in jobIds)
        {
            var probe = _probe(printerName, jobId);
            var one = SpoolJobProbe.Recheck(probe.StillQueued, probe.Status, probe.LookupFailed);

            switch (one)
            {
                case RecheckVerdict.Failed:
                    anyFailed = true;
                    break;

                case RecheckVerdict.StillPrinting:
                    anyStill = true;
                    break;

                case RecheckVerdict.Unknown:
                    anyUnknown = true;
                    break;
            }
        }

        if (anyUnknown)
        {
            return RecheckVerdict.Unknown;
        }

        if (anyFailed)
        {
            return RecheckVerdict.Failed;
        }

        return anyStill ? RecheckVerdict.StillPrinting : RecheckVerdict.Delivered;
    }

    /// <summary>把"其实已经打出来"的工单改成成功，并留一条日志</summary>
    private void PromoteToSuccess(PrintTicket ticket)
    {
        var verifiedAt = AppTime.ToDbText(_now());

        ticket.Status = TicketStatusSuccess;
        ticket.ErrMsg = null;
        ticket.VerifiedAt = verifiedAt;
        _repos.PrintTickets.Update(ticket, ticket.Id);

        TryRecordLog(
            ticket.OrderId,
            JobKitchen,
            OriginalPrinter(ticket),
            (int)(ticket.PaperCols ?? KitchenSlipTemplate.DefaultCols),
            (int)ticket.ItemCount,
            PrintVerdict.AllDelivered,
            $"与打印后台核对确认：纸已出（工单 {ticket.TicketNo}）",
            ticket.OperatorId ?? 0);
    }

    /// <summary>核对发现作业确实带错误位：保持/改成失败，并把原因写清</summary>
    /// <remarks>
    /// 只在本来就失败或未确认的工单上调用；原因不清空，避免把"缺纸"的信息抹掉。
    /// </remarks>
    private void MarkStillFailed(PrintTicket ticket)
    {
        var reason = string.IsNullOrWhiteSpace(ticket.ErrMsg)
            ? "与打印后台核对：作业带错误位（缺纸/脱机/暂停），没打出来"
            : ticket.ErrMsg;

        ticket.Status = TicketStatus.Fail;
        ticket.ErrMsg = reason;
        _repos.PrintTickets.Update(ticket, ticket.Id);
    }

    /// <summary>解析工单里的作业号（逗号分隔）；坏数据当作没有</summary>
    private static List<uint> ParseJobIds(string? jobIds)
    {
        if (string.IsNullOrWhiteSpace(jobIds))
        {
            return [];
        }

        var result = new List<uint>();

        foreach (var part in jobIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (uint.TryParse(part, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) &&
                id > 0)
            {
                result.Add(id);
            }
        }

        return result;
    }

    /// <summary>工单里记的明细行 id（旧格式：JSON 数组）</summary>
    private static IReadOnlyList<long> ParseTicketRows(string? itemsJson) =>
        ParseTicketContent(itemsJson).Rows;

    /// <summary>
    /// 把工单内容解析出来（新格式是快照 + 行 id，旧格式是行 id 数组）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要存快照</b>：原来只存明细行 id，补打时按 id 现查订单明细。
    /// 而"撤销退菜"是<b>物理删行</b>再重算 —— 删完之后那张工单按 id 一行也查不到，
    /// 补出来的纸就静默少了那几行，收银员与厨师都不会知道少了什么。
    /// </para>
    /// <para>
    /// <b>旧数据必须认得</b>：现场库里已经有"行 id 数组"格式的工单，
    /// 解析不出来就等于那些单永远补不了。所以顶层是数组时按老格式读（只有 Rows）。
    /// </para>
    /// </remarks>
    private static TicketContent ParseTicketContent(string? itemsJson)
    {
        if (string.IsNullOrWhiteSpace(itemsJson))
        {
            return TicketContent.Empty;
        }

        var text = itemsJson.TrimStart();

        try
        {
            // 旧格式：纯数组（只有行 id）
            if (text.StartsWith('['))
            {
                return new TicketContent([], JsonSerializer.Deserialize<long[]>(text) ?? []);
            }

            return JsonSerializer.Deserialize<TicketContent>(text) ?? TicketContent.Empty;
        }
        catch (JsonException)
        {
            return TicketContent.Empty;
        }
    }

    /// <summary>旧工单（没有快照）的补打内容：按行 id 现查明细并合并</summary>
    private static List<KitchenSlip> BuildSlipsFromRows(
        OrderDetail detail,
        IReadOnlyList<long> rowIds,
        string table)
    {
        if (rowIds.Count == 0)
        {
            return [];
        }

        var rows = detail.Lines.Lines.Where(l => rowIds.Contains(l.Id)).ToArray();

        // 与原单同样的规矩：按（标题 + 菜名）合并，同一样菜的数量合成一行
        var slips = new List<KitchenSlip>();
        var mergedAt = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var l in rows)
        {
            var kind = KitchenSlipKind.Of(l.ChangeType);
            var qty = Math.Max(1, l.ChangeType == ItemChangeType.Void ? l.Item.ChangeQty : l.EffectiveQty);
            var key = $"{kind}\u0000{l.DishName}";

            if (mergedAt.TryGetValue(key, out var at))
            {
                slips[at] = slips[at] with
                {
                    Qty = slips[at].Qty + qty,
                    Remark = string.IsNullOrWhiteSpace(slips[at].Remark) ? l.Remark : slips[at].Remark
                };
                continue;
            }

            mergedAt[key] = slips.Count;
            slips.Add(new KitchenSlip(kind, table, l.DishName, qty, l.Unit, l.Remark));
        }

        return slips;
    }

    /// <summary>把一张永远补不出来的工单标成"不再打"，并留下原因</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "标记失败只影响这张工单的后续提示，不能让补打流程抛异常。")]
    private void MarkUnprintable(PrintTicket ticket, string reason)
    {
        try
        {
            var row = _repos.PrintTickets.GetByKey(ticket.Id);

            if (row is null)
            {
                return;
            }

            row.Status = TicketStatus.Voided;
            row.ErrMsg = reason;
            _repos.PrintTickets.Update(row, ticket.Id);
        }
        catch (Exception ex)
        {
            _sink.Report(
                Steps.PrintReprint,
                StepVerdict.Degraded,
                $"工单 {ticket.Id} 无法补打，但「不再打」的标记没写进去（{ex.Message}）",
                ticket.OrderId,
                null,
                reason,
                _now);
        }
    }

    /// <summary>工单内容（落库格式）</summary>
    /// <param name="Slips">出纸内容快照 —— 明细被删之后靠它补打</param>
    /// <param name="Rows">明细行 id（回写归属用；旧格式只有这一项）</param>
    private sealed record TicketContent(IReadOnlyList<KitchenSlip> Slips, IReadOnlyList<long> Rows)
    {
        public static TicketContent Empty { get; } = new([], []);
    }

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>建一张工单记录（先记 PENDING，投递后改状态）</summary>
    /// <remarks>
    /// <c>printMode</c> 记的是这张工单怎么来的：<c>AUTO</c> 出单自动打、
    /// <c>MANUAL</c> 手动打、<c>REPRINT</c> 补打。
    /// <b>必须区分开</b> —— 回查"这张纸到底是自动出的还是人补的"全靠它。
    /// </remarks>
    private long CreateTicket(
        long orderId,
        string ticketType,
        IReadOnlyList<long> rowIds,
        IReadOnlyList<KitchenSlip> slips,
        int slipCount,
        Printer? printer,
        int cols,
        long operatorId,
        string printMode)
    {
        var ticket = new PrintTicket
        {
            OrderId = orderId,
            TicketNo = NextTicketNo(),
            TicketType = ticketType,
            PrinterId = printer?.Id,
            PrinterName = printer?.Name,
            PaperCols = cols,
            // 张数 = 纸的张数（一道菜一张），不是明细行数
            ItemCount = slipCount,
            // **存内容快照**（不只是行 id）：撤销退菜是物理删行，
            // 只按 id 现查会让事后补打静默少行
            ItemsJson = JsonSerializer.Serialize(new TicketContent(slips, rowIds)),
            PrintMode = printMode,
            Status = TicketStatusPending,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        };

        return _repos.PrintTickets.Insert(ticket);
    }

    /// <summary>
    /// 工单号：<c>K</c> + yyyyMMdd + 当天序号。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 序号的来源是"当天已有号的最大值 + 1"，**不是"当天条数 + 1"**。
    /// 用条数的后果：清理掉几条成功记录、或进程重启（工单是内存队列）之后，
    /// 编号会退回去与已经打出去的工单重号 —— 而工单号正是人回查"这张纸打过没有"的依据。
    /// </para>
    /// <para>工单号只是给人回查用的，不是账目凭据；真正的凭据是单号 <c>order_no</c>。</para>
    /// </remarks>
    private string NextTicketNo()
    {
        var date = AppTime.ToCompactDate(_now());
        var prefix = $"K{date}";

        var max = 0;

        foreach (var ticket in _repos.PrintTickets.All())
        {
            if (!ticket.TicketNo.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(
                    ticket.TicketNo[prefix.Length..],
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var seq) &&
                seq > max)
            {
                max = seq;
            }
        }

        return $"{prefix}{(max + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// 投递一份内容。
    /// </summary>
    /// <remarks>
    /// 这里**不把结果压成 bool**：三种结局（确认 / 已提交未确认 / 失败）
    /// 一路带到界面与工单状态上，因为"已提交未确认"正是最容易被误当成成功的那一档。
    /// </remarks>
    private PrintResult Dispatch(
        string jobType,
        Printer? printer,
        byte[] buffer,
        string text,
        string? label,
        int cols,
        List<string> files,
        PrintVerifyOptions? verify = null)
    {
        try
        {
            var result = _dispatcher.Dispatch(printer?.Name, buffer, text, jobType, label, cols, verify);

            if (result.FilePath is not null)
            {
                files.Add(result.FilePath);
            }

            return result;
        }
        catch (Exception ex) when (ex is not DomainException)
        {
            // 打印失败不能让整笔业务失败：单已经开了、钱已经收了，
            // 纸没出来是"少一张纸"，不该把已完成的收款回滚。
            // **不能只接 IO/InvalidOperation**：输出目录不可写会抛
            // UnauthorizedAccessException，它会一路穿到界面触发全局兜底整页重建，
            // 而那时工单已经建好、明细还没标派发 —— 下次出单就重复出纸。
            return new PrintResult(PrintDelivery.Failed, false, ex.Message);
        }
    }

    /// <summary>
    /// 这一批投递的确认预算。
    /// </summary>
    /// <remarks>
    /// <b>按"整批"给预算，而不是"每张 2 秒"</b>：打印机离线时逐菜投递会变成
    /// 10 道菜 × 2 秒 = 20 秒同步阻塞（界面假死，收银员以为程序崩了去强杀，
    /// 正好落在"纸出来了但没标派发"的窗口里）。整批封顶之后最坏也只卡几秒，
    /// 后面的纸直接按"已提交未确认"处理 —— 那是事实，也是要人去看一眼的事。
    /// </remarks>
    private PrintVerifyOptions VerifyFor(long deadline)
    {
        if (!_settings.Printer.VerifyDelivery)
        {
            return PrintVerifyOptions.Off;
        }

        var remaining = deadline - Environment.TickCount64;

        // 预算用完就不再等：剩下的纸一律"已提交未确认"，绝不谎报确认
        return remaining < MinimumVerifyBudgetMs
            ? PrintVerifyOptions.Off
            : new PrintVerifyOptions(
                true,
                (int)Math.Min(remaining, _settings.Printer.VerifyTimeoutMs));
    }

    /// <summary>
    /// 按三种结局给工单定状态（<c>SUCCESS</c> 只能由"全部确认"得到）。
    /// </summary>
    /// <remarks>
    /// 公开成静态方法是为了能在没有真打印机的情况下直接验算：
    /// 这台开发机上没有热敏机，"已提交未确认"这一档只能靠纯函数钉死。
    /// </remarks>
    public static string TicketStatusOf(int confirmed, int submitted, int total) =>
        confirmed >= total ? TicketStatusSuccess
        : confirmed + submitted <= 0 ? TicketStatusFail
        : TicketStatus.Unconfirmed;

    /// <summary>
    /// 一句话说清这一批纸到底怎么了。
    /// </summary>
    /// <remarks>
    /// <b>必须把"已确认"和"已提交未确认"分开数</b>：
    /// 合成一句"已出 3 张"就是把"可能没出来"说成了"出来了"。
    /// </remarks>
    public static string Describe(int confirmed, int submitted, int total, string failuresText)
    {
        if (confirmed >= total)
        {
            return $"已出 {total} 张（已确认出纸）";
        }

        var missing = total - confirmed - submitted;

        var parts = new List<string>(3);

        if (confirmed > 0)
        {
            parts.Add($"已确认 {confirmed} 张");
        }

        if (submitted > 0)
        {
            // **不说"失败"**：这几张多半已经在队列里等着出纸了，
            // 说成失败会有人去补打一张，厨房就收到两份同样的单。
            // 程序会在几秒后回打印后台核对，出来就自动改成成功。
            parts.Add($"已提交待确认 {submitted} 张（正在与打印队列核对，纸出来了会自动转成已打印）");
        }

        if (missing > 0)
        {
            parts.Add($"未送达 {missing} 张");
        }

        var summary = $"共 {total} 张：{string.Join("，", parts)}";

        return string.IsNullOrWhiteSpace(failuresText) ? summary : $"{summary}。原因：{failuresText}";
    }

    /// <summary>更新工单状态，并（可选）记下这一批的打印作业号。</summary>
    /// <remarks>
    /// 作业号只在"已提交未确认/失败"时有意义：它们是事后复核的唯一线索。
    /// 已确认出纸的工单不需要复核，但一起记下来也无害（复核时按状态跳过）。
    /// </remarks>
    private void UpdateTicketStatus(
        long ticketId,
        string status,
        string? message,
        IReadOnlyList<uint>? jobIds = null)
    {
        var ticket = _repos.PrintTickets.GetByKey(ticketId);
        if (ticket is null)
        {
            return;
        }

        ticket.Status = status;
        ticket.ErrMsg = status == TicketStatusSuccess ? null : message;

        if (jobIds is { Count: > 0 })
        {
            ticket.JobIds = string.Join(',', jobIds);
        }

        _repos.PrintTickets.Update(ticket, ticketId);
    }

    /// <summary>
    /// 写一行打印日志（**旁路**）—— 失败只上报，绝不打断出单。
    /// </summary>
    /// <remarks>
    /// 日志没写进去的后果只是"少一条记录"；让它抛出去则会把已经打出来的纸
    /// 变成"没标已派发"，下次出单重复出纸 —— 两害相权，这才是更大的那个。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打印日志是旁路：写不进去只能上报，不能让一次已完成的出单失败。")]
    private void TryRecordLog(
        long orderId,
        string jobType,
        Printer? printer,
        int cols,
        int itemCount,
        PrintVerdict verdict,
        string message,
        long operatorId)
    {
        try
        {
            RecordLog(orderId, jobType, printer, cols, itemCount, verdict, message, operatorId);
        }
        catch (Exception ex)
        {
            _sink.Report(
                jobType == JobReceipt ? Steps.PrintReceipt : Steps.PrintKitchen,
                StepVerdict.Degraded,
                $"纸已投递，但打印日志没写进去（{ex.Message}）",
                orderId,
                null,
                ex.GetType().Name,
                _now);
        }
    }

    private void RecordLog(
        long orderId,
        string jobType,
        Printer? printer,
        int cols,
        int itemCount,
        PrintVerdict verdict,
        string message,
        long operatorId)
    {
        _repos.PrintLogs.Insert(new PrintLog
        {
            OrderId = orderId,
            JobType = jobType,
            PrinterId = printer?.Id,
            PrinterName = printer?.Name,
            PaperCols = cols,
            ItemCount = itemCount,

            // 日志状态只有 SUCCESS / FAIL 两档：print_log 的 status 列带
            // CHECK(status IN ('SUCCESS','FAIL')) 约束（v3 表结构不许在这里漂移）。
            // "已提交未确认"一律记 FAIL —— 它确实不是成功；具体差在哪写在 ErrMsg 里。
            Status = verdict == PrintVerdict.AllDelivered ? TicketStatusSuccess : TicketStatusFail,
            ErrMsg = verdict == PrintVerdict.AllDelivered ? null : message,
            OperatorId = operatorId,
            CreatedAt = AppTime.ToDbText(_now())
        });
    }

    /// <summary>打印结论 → 通用步骤判定（中央上报用）</summary>
    private static StepVerdict VerdictToStep(PrintVerdict verdict) => verdict switch
    {
        PrintVerdict.AllDelivered => StepVerdict.Ok,
        PrintVerdict.NothingToDo => StepVerdict.Ok,
        PrintVerdict.PartlyDelivered => StepVerdict.Degraded,
        _ => StepVerdict.Failed
    };
}
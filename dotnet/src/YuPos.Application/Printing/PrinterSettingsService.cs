using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Application.Printing;

/// <summary>
/// 打印机设置：登记打印机、设默认、分类绑定、测试打印。
///
/// <para><b>为什么要区分"用途"</b>：厨房机与小票机的纸、字号、内容完全不同，
/// 混用会打出没法用的纸（厨房单打到 58mm 上、小票打到 80mm 上）。
/// 所以登记时就必须选用途，而且<b>同一台 Windows 打印机可以登记两次</b>
/// （一次小票、一次厨房）—— 只有一个出口的小店常见这种做法。</para>
///
/// <para><b>默认机每种用途各一台</b>：设新的默认会把同用途的旧的取消，
/// 否则"哪台才是默认"就说不清了。</para>
/// </summary>
public sealed class PrinterSettingsService
{
    private readonly Repositories _repos;

    public PrinterSettingsService(Repositories repositories) =>
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));

    // ─────────────────────────── 查询 ───────────────────────────

    /// <summary>全部打印机（默认机在前）</summary>
    public IReadOnlyList<Printer> All() =>
        [.. _repos.Printers.All()
            .OrderBy(p => p.Usage == PrinterUsage.Receipt ? 0 : 1)
            .ThenByDescending(p => p.IsDefault)
            .ThenBy(p => p.Id)];

    /// <summary>本机已安装的 Windows 打印机（供下拉选择）</summary>
    public static IReadOnlyList<string> InstalledPrinters() => PrinterDiscovery.List();

    /// <summary>某个用途的候选项（启用中的）</summary>
    public IReadOnlyList<Printer> ByUsage(string usage) =>
        [.. _repos.Printers.All()
            .Where(p => p.Usage == usage && p.IsEnabled)
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Id)];

    // ─────────────────────────── 登记 ───────────────────────────

    /// <summary>新增一台打印机</summary>
    public Printer Add(string name, string usage, int paperCols, int cutMode = 0, bool isDefault = false, string? remark = null)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("打印机名不能为空（就是 Windows 里那台打印机的名字）");
        }

        RequireUsage(usage);
        RequirePaperCols(paperCols);
        RequireNameFree(name: trimmed, usage, excludeId: null);

        var anyOfUsage = _repos.Printers.All().Any(p => p.Usage == usage && p.IsEnabled);

        var printer = new Printer
        {
            Name = trimmed,
            Usage = usage,
            PaperCols = paperCols,
            CutMode = cutMode,
            // 某种用途的第一台自动成为默认：否则收银页会"没有默认小票机"而打不出票
            IsDefault = isDefault || !anyOfUsage,
            IsEnabled = true,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            CreatedAt = AppTime.ToDbText(DateTime.Now)
        };

        printer.Id = _repos.Printers.Insert(printer);

        if (printer.IsDefault)
        {
            ClearOtherDefaults(printer);
        }

        return printer;
    }

    /// <summary>修改打印机</summary>
    public void Update(long printerId, string name, string usage, int paperCols, int cutMode, string? remark = null)
    {
        var printer = Require(printerId);
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("打印机名不能为空");
        }

        RequireUsage(usage);
        RequirePaperCols(paperCols);
        RequireNameFree(trimmed, usage, excludeId: printerId);

        // 改了用途之后，原来的"默认"就跨用途了，这里一并清掉
        var usageChanged = !string.Equals(printer.Usage, usage, StringComparison.Ordinal);

        printer.Name = trimmed;
        printer.Usage = usage;
        printer.PaperCols = paperCols;
        printer.CutMode = cutMode;
        printer.Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        printer.UpdatedAt = AppTime.ToDbText(DateTime.Now);

        if (usageChanged)
        {
            printer.IsDefault = false;
        }

        _repos.Printers.Update(printer, printerId);
    }

    /// <summary>设为本用途的默认机（同用途其它机自动取消默认）</summary>
    public void SetDefault(long printerId)
    {
        var printer = Require(printerId);

        printer.IsDefault = true;
        printer.IsEnabled = true;
        printer.UpdatedAt = AppTime.ToDbText(DateTime.Now);

        _repos.Printers.Update(printer, printerId);
        ClearOtherDefaults(printer);
    }

    public void SetEnabled(long printerId, bool enabled)
    {
        var printer = Require(printerId);
        printer.IsEnabled = enabled;
        printer.UpdatedAt = AppTime.ToDbText(DateTime.Now);

        // 停用默认机要顺手把默认取消掉，否则"默认机是停用的"这种状态会一直留着
        if (!enabled)
        {
            printer.IsDefault = false;
        }

        _repos.Printers.Update(printer, printerId);
    }

    /// <summary>
    /// 删除打印机。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>打过单的打印机不能删</b>：<c>print_ticket</c> 与 <c>print_log</c> 的外键指着它。
    /// 直接删会抛 <c>SQLite Error 19: FOREIGN KEY constraint failed</c> ——
    /// 界面上弹的是一句英文报错，收银员看不懂（日志里同一个人连试了三次），
    /// 而且历史单据的引用也会悬空。
    /// 这与"卖过的菜只能停用不能删除"是同一个道理：<b>有历史的记录只停用、不抹掉</b>。
    /// </para>
    /// <para>
    /// 菜品上"指定出品口"指向它的，删除前先置空 —— 那只是出单路由，没有历史价值，
    /// 清掉之后菜品会退回按分类/默认厨房机出单。
    /// </para>
    /// </remarks>
    public void Delete(long printerId)
    {
        var printer = Require(printerId);

        // 工单已改为内存保存：库里的是历史遗留行，内存里的是本次运行的，两者都算"打过单"
        var tickets = CountReferencing("print_ticket", printerId)
            + _repos.PrintTickets.All().Count(t => t.PrinterId == printerId);
        var logs = CountReferencing("print_log", printerId);

        if (tickets + logs > 0)
        {
            throw new DomainValidationException(
                $"「{printer.Name}」已经打过 {tickets} 张单（另有 {logs} 条打印日志），"
                + "删掉会让这些历史记录指向不存在的机器。请改用「停用」。");
        }

        // 菜品上"指定出品口"的清空（没有历史价值，清掉不亏）
        Execute("UPDATE dish SET kitchen_printer_id = NULL WHERE kitchen_printer_id = $id;", printerId);

        // 精确解绑（通用仓储的 Delete 只按 category_id 删，会把该分类的所有绑定一起删掉）
        _repos.CategoryPrinters.UnbindPrintersAll(printerId);

        try
        {
            _repos.Printers.Delete(printerId);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // 兜一层：将来若又有新表引用 printer，也要给人一句能看懂的话，
            // 而不是把 SQLite 的英文错误直接甩到界面上
            throw new DomainValidationException(
                $"「{printer.Name}」还被其它记录引用着，暂时删不掉。请改用「停用」。（{ex.Message}）");
        }
    }

    /// <summary>数一数有多少条记录引用这台打印机</summary>
    private long CountReferencing(string table, long printerId)
    {
        using var command = _repos.Connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE printer_id = $id;";
        command.Parameters.AddWithValue("$id", printerId);

        return System.Convert.ToInt64(
            command.ExecuteScalar() ?? 0L,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Execute(string sql, long printerId)
    {
        using var command = _repos.Connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", printerId);
        command.ExecuteNonQuery();
    }

    // ─────────────────────────── 分类绑定 ───────────────────────────

    /// <summary>某分类绑定的出品口</summary>
    public IReadOnlyList<Printer> PrintersOf(long categoryId)
    {
        var ids = _repos.CategoryPrinters.PrinterIdsOf(categoryId).ToHashSet();

        return [.. _repos.Printers.All().Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id)];
    }

    /// <summary>绑定 / 解除绑定（分类 → 出品口）。一个分类可以绑多台，实现一菜多打。</summary>
    public void Bind(long categoryId, long printerId, bool bound)
    {
        _ = _repos.Categories.GetByKey(categoryId) ?? throw new DomainNotFoundException("分类不存在");
        var printer = Require(printerId);

        if (string.Equals(printer.Usage, PrinterUsage.Receipt, StringComparison.Ordinal))
        {
            throw new DomainValidationException("小票机不能绑成出品口；分类只能绑厨房机");
        }

        if (bound)
        {
            _repos.CategoryPrinters.Bind(categoryId, printerId);
        }
        else
        {
            _repos.CategoryPrinters.Unbind(categoryId, printerId);
        }
    }

    // ─────────────────────────── 测试打印 ───────────────────────────

    /// <summary>
    /// 打一张测试页。
    /// </summary>
    /// <remarks>
    /// 装机时用它确认三件事：<b>没打错机器</b>（纸上印着打印机名）、
    /// <b>纸宽填对了</b>（数字尺正好占满一行）、<b>中文不乱码</b>
    /// （印一行中文）。这三样都是"纸出来了才知道"的问题。
    /// </remarks>
    public PrintResult PrintTestPage(long printerId, PrintDispatcher dispatcher, Func<DateTime>? now = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        var printer = Require(printerId);

        var data = new TestPageTemplate.TestPageData(
            printer.Name,
            string.Equals(printer.Usage, PrinterUsage.Receipt, StringComparison.Ordinal) ? "小票机" : "厨房机",
            (int)printer.PaperCols,
            AppTime.ToDbText((now ?? (() => AppTime.Now))()));

        return dispatcher.Dispatch(
            printer.Name,
            TestPageTemplate.BuildBuffer(data),
            TestPageTemplate.RenderText(data),
            "test",
            printer.Name,
            (int)printer.PaperCols);
    }

    // ─────────────────────────── 内部 ───────────────────────────

    private Printer Require(long printerId) =>
        _repos.Printers.GetByKey(printerId) ?? throw new DomainNotFoundException("打印机不存在");

    private static void RequireUsage(string usage)
    {
        if (!string.Equals(usage, PrinterUsage.Receipt, StringComparison.Ordinal) &&
            !string.Equals(usage, PrinterUsage.Kitchen, StringComparison.Ordinal))
        {
            throw new DomainValidationException("用途只能是「小票机」或「厨房机」");
        }
    }

    /// <summary>纸宽只允许常见值：乱填会把整张纸打成乱版。</summary>
    private static void RequirePaperCols(int paperCols)
    {
        if (paperCols is not (32 or 48))
        {
            throw new DomainValidationException("纸条宽度只能是 32 列（58mm）或 48 列（80mm）");
        }
    }

    /// <summary>
    /// 同一台 Windows 打印机在同一用途下只能登记一次。
    /// </summary>
    /// <remarks>
    /// 库里有唯一索引（<c>ux_printer_name_usage</c>）兜底，
    /// 但那里报的是英文约束错误，界面上没法看，所以先拦一道给中文提示。
    /// 注意：**允许**同一台机器登记成两种用途（小店只有一个出口时很常见）。
    /// </remarks>
    private void RequireNameFree(string name, string usage, long? excludeId)
    {
        var clash = _repos.Printers.All().Any(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Usage, usage, StringComparison.Ordinal)
            && (excludeId is null || p.Id != excludeId));

        if (clash)
        {
            var usageText = string.Equals(usage, PrinterUsage.Receipt, StringComparison.Ordinal) ? "小票机" : "厨房机";
            throw new DomainValidationException($"「{name}」已经登记过{usageText}了");
        }
    }

    private void ClearOtherDefaults(Printer keeper)
    {
        var now = AppTime.ToDbText(DateTime.Now);

        foreach (var other in _repos.Printers.All()
            .Where(p => p.Id != keeper.Id && p.Usage == keeper.Usage && p.IsDefault)
            .ToArray())
        {
            other.IsDefault = false;
            other.UpdatedAt = now;
            _repos.Printers.Update(other, other.Id);
        }
    }
}

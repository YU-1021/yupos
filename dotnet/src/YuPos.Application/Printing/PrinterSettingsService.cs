using YuPos.Data.Files;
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
/// <para><b>打印机存在哪</b>：配置文件（<c>app-config.json</c>），与桌台、操作员同一个文件。
/// 打印机是"装一次就很少动"的东西，没必要占数据库的表；数据库只放订单。</para>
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
    private readonly Menu.MenuService _menu;
    private readonly AppConfigStore _config;

    public PrinterSettingsService(Repositories repositories, Menu.MenuService menu, AppConfigStore config)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _menu = menu ?? throw new ArgumentNullException(nameof(menu));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>配置文件路径（界面上要显示出来）</summary>
    public string ConfigPath => _config.Path;

    /// <summary>重新从磁盘读配置（记事本改完用）</summary>
    public void Reload() => _config.ReloadFromDisk();

    // ─────────────────────────── 查询 ───────────────────────────

    /// <summary>全部打印机（默认机在前）</summary>
    public IReadOnlyList<Printer> All() =>
        [.. _config.Printers
            .Select(AppConfigFile.ToEntity)
            .OrderBy(p => p.Usage == PrinterUsage.Receipt ? 0 : 1)
            .ThenByDescending(p => p.IsDefault)
            .ThenBy(p => p.Id)];

    /// <summary>本机已安装的 Windows 打印机（供下拉选择）</summary>
    public static IReadOnlyList<string> InstalledPrinters() => PrinterDiscovery.List();

    /// <summary>某个用途的候选项（启用中的）</summary>
    public IReadOnlyList<Printer> ByUsage(string usage) =>
        [.. _config.Printers
            .Where(p => string.Equals(p.Usage, usage, StringComparison.Ordinal) && p.IsEnabled)
            .Select(AppConfigFile.ToEntity)
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Id)];

    // ─────────────────────────── 登记 ───────────────────────────

    /// <summary>新增一台打印机</summary>
    /// <param name="name">Windows 里的打印机名</param>
    /// <param name="usage">用途，见 <see cref="PrinterUsage"/></param>
    /// <param name="paperCols">纸宽列数（58mm=32 / 80mm=48）</param>
    /// <param name="isDefault">是否设为该用途的默认机</param>
    /// <param name="remark">备注</param>
    /// <param name="cutMode">切纸方式：full / partial / none（空 = 全切）</param>
    public Printer Add(
        string name,
        string usage,
        int paperCols,
        bool isDefault = false,
        string? remark = null,
        string? cutMode = null)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("打印机名不能为空（就是 Windows 里那台打印机的名字）");
        }

        RequireUsage(usage);
        RequirePaperCols(paperCols);

        // 某种用途的第一台自动成为默认：否则收银页会"没有默认小票机"而打不出票
        var becomesDefault = isDefault || !_config.Printers.Any(p =>
            string.Equals(p.Usage, usage, StringComparison.Ordinal) && p.IsEnabled);

        var row = new PrinterRow(
            _config.NextPrinterId(),
            trimmed,
            usage,
            paperCols,
            becomesDefault,
            true,
            string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            NormalizeCutMode(cutMode));

        _config.Mutate(document =>
        {
            RequireNameFree(document, trimmed, usage, excludeId: null);

            var rows = row.IsDefault ? WithoutDefaults(document.Printers, usage, row.Id) : document.Printers;

            return document with { Printers = [.. rows, row] };
        });

        return AppConfigFile.ToEntity(row);
    }

    /// <summary>修改打印机</summary>
    /// <param name="printerId">打印机 id</param>
    /// <param name="name">Windows 里的打印机名</param>
    /// <param name="usage">用途</param>
    /// <param name="paperCols">纸宽列数</param>
    /// <param name="remark">备注</param>
    /// <param name="cutMode">切纸方式：full / partial / none（空 = 保持原值）</param>
    public void Update(
        long printerId,
        string name,
        string usage,
        int paperCols,
        string? remark = null,
        string? cutMode = null)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("打印机名不能为空");
        }

        RequireUsage(usage);
        RequirePaperCols(paperCols);

        _config.Mutate(document =>
        {
            var printer = Require(document, printerId);

            RequireNameFree(document, trimmed, usage, excludeId: printerId);

            // 改了用途之后，原来的"默认"就跨用途了，这里一并清掉
            var usageChanged = !string.Equals(printer.Usage, usage, StringComparison.Ordinal);

            var updated = printer with
            {
                Name = trimmed,
                Usage = usage,
                PaperCols = paperCols,
                Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
                CutMode = string.IsNullOrWhiteSpace(cutMode)
                    ? printer.CutMode
                    : NormalizeCutMode(cutMode),
                IsDefault = usageChanged ? false : printer.IsDefault
            };

            var rows = Replace(document.Printers, updated);

            return document with
            {
                Printers = updated.IsDefault ? WithoutDefaults(rows, usage, updated.Id) : rows
            };
        });
    }

    /// <summary>设为本用途的默认机（同用途其它机自动取消默认）</summary>
    public void SetDefault(long printerId) =>
        _config.Mutate(document =>
        {
            var printer = Require(document, printerId);

            var updated = printer with { IsDefault = true, IsEnabled = true };

            return document with
            {
                Printers = WithoutDefaults(Replace(document.Printers, updated), updated.Usage, updated.Id)
            };
        });

    public void SetEnabled(long printerId, bool enabled) =>
        _config.Mutate(document =>
        {
            var printer = Require(document, printerId);

            // 停用默认机要顺手把默认取消掉，否则"默认机是停用的"这种状态会一直留着
            var updated = printer with
            {
                IsEnabled = enabled,
                IsDefault = enabled ? printer.IsDefault : false
            };

            return document with { Printers = Replace(document.Printers, updated) };
        });

    /// <summary>
    /// 删除打印机。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>打过单的打印机不能删</b>：<c>print_ticket</c> 与 <c>print_log</c> 里记着它
    /// （v3 起不再有外键，但删了之后"这张单是哪台机器打的"就查不到了），
    /// 历史记录会指向一台不存在的机器。这与"卖过的菜只能停用不能删除"是同一个道理：
    /// <b>有历史的记录只停用、不抹掉</b>。
    /// </para>
    /// <para>
    /// 菜品上"指定出品口"与分类绑定的，删除前先清掉 —— 那只是出单路由，没有历史价值，
    /// 清掉之后会退回按分类/默认厨房机出单。
    /// </para>
    /// </remarks>
    public void Delete(long printerId)
    {
        var printer = Require(_config.Snapshot(), printerId);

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

        // 菜品上"指定出品口"的清空 + 分类绑定的解除：两者都在 menu.json 里
        _ = _menu.ClearKitchenPrinter(printerId);
        _ = _menu.ClearPrinterBindings(printerId);

        _config.Mutate(document => document with
        {
            Printers = [.. document.Printers.Where(p => p.Id != printerId)]
        });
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

    // ─────────────────────────── 分类绑定 ───────────────────────────

    /// <summary>某分类绑定的出品口</summary>
    public IReadOnlyList<Printer> PrintersOf(long categoryId)
    {
        var ids = _menu.PrinterIdsOf(categoryId).ToHashSet();

        return [.. _config.Printers
            .Where(p => ids.Contains(p.Id))
            .Select(AppConfigFile.ToEntity)
            .OrderBy(p => p.Id)];
    }

    /// <summary>绑定 / 解除绑定（分类 → 出品口）。一个分类可以绑多台，实现一菜多打。</summary>
    public void Bind(long categoryId, long printerId, bool bound)
    {
        if (!_menu.CategoryExists(categoryId))
        {
            throw new DomainNotFoundException("分类不存在");
        }

        var printer = Require(_config.Snapshot(), printerId);

        if (string.Equals(printer.Usage, PrinterUsage.Receipt, StringComparison.Ordinal))
        {
            throw new DomainValidationException("小票机不能绑成出品口；分类只能绑厨房机");
        }

        // 绑定跟着菜单走（menu.json）：它是"哪类菜从哪个口出"的路由规则
        _menu.BindPrinter(categoryId, printerId, bound);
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

        var printer = Require(_config.Snapshot(), printerId);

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

    private static PrinterRow Require(AppConfigDocument document, long printerId) =>
        document.Printers.FirstOrDefault(p => p.Id == printerId)
        ?? throw new DomainNotFoundException("打印机不存在");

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
    /// 切纸方式收敛成 full / partial / none（空 = 全切）。
    /// </summary>
    /// <remarks>
    /// 不认识的值直接报错，而不是默默当全切 —— 店主以为设了半切、实际在卡刀，
    /// 那种"设了没用"最难查。
    /// </remarks>
    private static string NormalizeCutMode(string? cutMode)
    {
        if (string.IsNullOrWhiteSpace(cutMode))
        {
            return KitchenSlipTemplate.CutMode.Default;
        }

        var normalized = KitchenSlipTemplate.CutMode.Normalize(cutMode);

        return normalized;
    }

    /// <summary>
    /// 同一台 Windows 打印机在同一用途下只能登记一次。
    /// </summary>
    /// <remarks>
    /// 注意：**允许**同一台机器登记成两种用途（小店只有一个出口时很常见）。
    /// </remarks>
    private static void RequireNameFree(
        AppConfigDocument document,
        string name,
        string usage,
        long? excludeId)
    {
        var clash = document.Printers.Any(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Usage, usage, StringComparison.Ordinal)
            && (excludeId is null || p.Id != excludeId));

        if (clash)
        {
            var usageText = string.Equals(usage, PrinterUsage.Receipt, StringComparison.Ordinal) ? "小票机" : "厨房机";
            throw new DomainValidationException($"「{name}」已经登记过{usageText}了");
        }
    }

    private static IReadOnlyList<PrinterRow> Replace(IReadOnlyList<PrinterRow> rows, PrinterRow updated) =>
        [.. rows.Select(p => p.Id == updated.Id ? updated : p)];

    /// <summary>把同用途 <b>其它</b> 机的默认取消（每种用途只能有一台默认）</summary>
    /// <param name="rows">当前全部打印机</param>
    /// <param name="usage">用途</param>
    /// <param name="keepId">要保留默认的那台 —— 不能连它自己一起清掉</param>
    private static IReadOnlyList<PrinterRow> WithoutDefaults(
        IReadOnlyList<PrinterRow> rows,
        string usage,
        long keepId) =>
        [.. rows.Select(p => p.Id != keepId
            && string.Equals(p.Usage, usage, StringComparison.Ordinal)
            && p.IsDefault
                ? p with { IsDefault = false }
                : p)];
}

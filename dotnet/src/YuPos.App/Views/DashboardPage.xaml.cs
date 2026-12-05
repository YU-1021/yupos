using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
// 弹窗统一走 HandyControl（与其余界面同一套外观与按钮顺序）
using MessageBox = HandyControl.Controls.MessageBox;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Domain;
using YuPos.Data.Sqlite;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.App.Views;

/// <summary>
/// 自检面板：出问题时第一眼看的地方 + 调试期的运维工具。
///
/// <para>
/// 收银机出问题时，店主能做的第一件事就是打开这一页：
/// 看模式对不对、库在哪、数据有多少。比让人远程连进来问"你那边什么情况"快得多。
/// </para>
///
/// <para>
/// <b>「清空所有订单」是调试工具</b>：反复测点单/收款/打印时不必重建整个库
/// （菜单、桌台、操作员都留着）。正式营业后这个按钮会一直保留 ——
/// 它经过明确确认，且按钮上写清了"测试用"。
/// </para>
/// </summary>
public partial class DashboardPage : UserControl
{
    private readonly AppServices _services;

    /// <summary>待补打的厨房工单（列表直接绑它）</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<YuPos.Application.Printing.FailedPrintJob> _reprints = [];

    /// <summary>对账发现的问题（列表直接绑它）</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<ReconcileRow> _reconcile = [];

    /// <summary>本次运行内没成功的关键步骤（列表直接绑它）</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<StepRow> _steps = [];

    public DashboardPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();
        Reload();
    }

    /// <summary>重新读取状态与统计</summary>
    public void Reload()
    {
        var simulating = _services.IsSimulating;

        ModeText.Text = simulating ? "模拟模式（不会真实扣款与打印）" : "生产模式";
        ModeText.Foreground = (Brush)FindResource(simulating ? "Danger" : "Ok");

        ShopText.Text = $"{_services.Settings.App.ShopName}　机器号 {_services.Settings.App.MachineNo}";
        OperatorText.Text = _services.Session.IsSignedIn ? _services.Session.DisplayName : "未登录";
        DatabaseText.Text = AppServices.DatabaseFile;

        // **实时解析**：输出目录可以在设置页改，而 `_services.OutputDir` 是装配时算死的。
        // 原来这两处会不一致 —— 面板显示旧路径，而下面的备份列表已经在读新路径。
        OutputText.Text = OutputPaths.Resolve(_services.Settings.App.OutputDir);
        MenuFileText.Text = _services.Menu.Path;

        var repos = _services.Repositories;

        // 桌台与菜单都在配置文件里，不在库里 —— 数错来源会让店主以为数据丢了
        var tables = _services.Config.Tables.Count;

        // 菜单在 menu.json，不在库里 —— 数错来源会让店主以为菜单丢了
        var dishes = _services.MenuAdmin.AllDishes(includeDisabled: true).Count;
        var categories = _services.MenuAdmin.Categories(includeDisabled: true).Count;
        var orders = repos.Orders.All().Count;

        TableCountText.Text = $"{tables} 张";
        MenuCountText.Text = $"{categories} 个分类 / {dishes} 道菜";
        OrderCountText.Text = $"{orders} 张（未结账 {_services.Orders.ListPending().Count} 张）";

        ClearOrdersButton.IsEnabled = orders > 0;

        // 生产模式下干脆不显示这个按钮：它和「打开输出目录」上下相邻，
        // 而收银员是在点按钮的节奏里操作的 —— 点错一次的代价是整天的账目。
        ClearOrdersButton.Visibility = string.Equals(
            _services.Settings.App.Mode,
            AppMode.Prod,
            StringComparison.Ordinal)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ReloadLog();
        ReloadBackup();
        ReloadReconciliation();
        ReloadSteps();
        ReloadReprints();

        // 补打/作废之后顶栏红条要跟着变短
        _services.Alerts.NotifyChanged();

        var applied = DatabaseMigrator.GetSchemaVersion(_services.Connection);
        FooterText.Text = $"数据库结构 v{applied}　当前版本 {typeof(App).Assembly.GetName().Version}";
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        Reload();
        HideMessage();
    }

    /// <summary>
    /// 刷新运行日志区（路径 + 最近报错）。
    /// </summary>
    /// <remarks>
    /// **只显示当天的报错**：收银员要的是"刚才那次崩是什么原因"，
    /// 把几十兆的历史翻出来只会淹掉真正要看的那一条。
    /// </remarks>
    private void ReloadLog()
    {
        // 指向**今天的日期文件夹**：出问题的人是来"把今天的日志找出来"的，
        // 直接给到那一层，少点两下
        var dir = YuPos.App.Diagnostics.AppLog.TodayDirectory
            ?? YuPos.App.Diagnostics.AppLog.Directory;

        LogPathText.Text = string.IsNullOrEmpty(dir)
            ? "日志没有初始化（写日志失败不影响收银，但出问题就查不到了）"
            : dir;

        var errors = YuPos.App.Diagnostics.AppLog.RecentErrors();

        LogList.ItemsSource = errors;
        LogEmptyText.Visibility = errors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 刷新「收款对账」。
    /// </summary>
    /// <remarks>
    /// <b>只提醒、不动手</b>：钱的事程序不许自己猜着改（见
    /// <c>ReconciliationService</c> 的类注释）。这里把三类问题的
    /// "是什么 + 该怎么办"两句话摆出来，剩下的由店主决定。
    /// </remarks>
    private void ReloadReconciliation()
    {
        IReadOnlyList<YuPos.Application.Payments.ReconciliationProblem> problems;

        try
        {
            problems = _services.Reconciliation.Problems();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // 对账查不动不该让整页崩：写清原因，别的区块照常显示
            _reconcile.Clear();
            ReconcileList.ItemsSource = _reconcile;
            ReconcileEmptyText.Visibility = Visibility.Collapsed;
            ReconcileText.Text = $"对账查不出来：{ex.Message}";
            ReconcileText.Foreground = (Brush)FindResource("Danger");
            return;
        }

        _reconcile.Clear();

        foreach (var p in problems)
        {
            _reconcile.Add(new ReconcileRow(
                $"{KindText(p.Kind)}　{p.OrderNo}　{p.TableText}",
                p.Message,
                p.Action));
        }

        ReconcileList.ItemsSource = _reconcile;

        var snapshot = _services.Alerts.Snapshot();

        ReconcileText.Text = snapshot.HasAny
            ? snapshot.Headline
            : "一切正常：没有收款待核对、没有账实不符、没有过夜挂单。";

        ReconcileText.Foreground = (Brush)FindResource(snapshot.HasMoneyIssue ? "Danger" : snapshot.HasAny ? "Warn" : "Ok");
        ReconcileEmptyText.Visibility = problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string KindText(YuPos.Application.Payments.ReconciliationKind kind) => kind switch
    {
        YuPos.Application.Payments.ReconciliationKind.PaymentUnknown => "收款待核对",
        YuPos.Application.Payments.ReconciliationKind.PaymentMismatch => "账实不符",
        YuPos.Application.Payments.ReconciliationKind.OpenOrder => "挂单过夜",
        _ => "对账"
    };

    /// <summary>
    /// 刷新「关键步骤」：只列没成功的。
    /// </summary>
    /// <remarks>
    /// 成功的那几百条会把真正要看的三条淹掉 —— 自检面板的用途是"排障"，
    /// 不是"流水账"。成功与否的分界就是 <c>StepVerdict.Ok</c>。
    /// </remarks>
    private void ReloadSteps()
    {
        var events = _services.Alerts.Snapshot().RecentEvents
            .Where(e => e.Verdict != YuPos.Application.Common.StepVerdict.Ok)
            .ToArray();

        _steps.Clear();

        // **数据层告警也放这里**：某一行 qty 被手工写坏时，读取会按默认值继续，
        // 但"金额按 0 算"这种事必须有人看得见 —— 否则错得很安静。
        foreach (var warning in YuPos.Data.Diagnostics.DataWarnings.All)
        {
            _steps.Add(new StepRow("数据告警", warning));
        }

        foreach (var e in events)
        {
            _steps.Add(new StepRow(
                $"{StepText(e.Step)}　{e.Verdict}　{e.At:HH:mm:ss}　{(string.IsNullOrWhiteSpace(e.OrderNo) ? string.Empty : e.OrderNo)}",
                string.IsNullOrWhiteSpace(e.Detail) ? e.Message : $"{e.Message}（{e.Detail}）"));
        }

        StepList.ItemsSource = _steps;
        StepEmptyText.Visibility = _steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string StepText(string step) => step switch
    {
        YuPos.Application.Common.Steps.PrintKitchen => "出单到厨房",
        YuPos.Application.Common.Steps.PrintReceipt => "打消费小票",
        YuPos.Application.Common.Steps.PrintReprint => "补打厨房单",
        YuPos.Application.Common.Steps.PayCash => "现金收款",
        YuPos.Application.Common.Steps.PayWechat => "微信收款",
        YuPos.Application.Common.Steps.PaySettle => "结账记账",
        _ => step
    };

    /// <summary>
    /// 刷新「待补打」列表。
    /// </summary>
    /// <remarks>
    /// 打印失败**不自动重试**（用户定稿），所以这一页就是"缺了哪张纸"的唯一出处 ——
    /// 出单报错时那句话会把人指到这里。
    /// </remarks>
    private void ReloadReprints()
    {
        var jobs = _services.Printing.PendingReprints();

        _reprints.Clear();
        foreach (var job in jobs)
        {
            _reprints.Add(job);
        }

        ReprintList.ItemsSource = _reprints;
        ReprintEmptyText.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 一张都没有时"全部重打"没有意义，直接藏起来
        ReprintAllButton.Visibility = jobs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnReprintOne(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: YuPos.Application.Printing.FailedPrintJob job })
        {
            return;
        }

        try
        {
            var outcome = _services.Printing.ReprintTicket(job.TicketId, _services.Session.RequireOperatorId());
            ShowMessage(outcome.Message, isError: outcome.IsProblem);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }

        ReloadReprints();

        // 补完之后顶栏红条要跟着变短 —— 只刷本页列表的话，
        // 红条会一直挂着"厨房单未送达 3 张"，人要么白跑去厨房对数、要么学会无视红条
        _services.Alerts.NotifyChanged();
    }

    private void OnReprintAll(object sender, RoutedEventArgs e)
    {
        var jobs = _reprints.ToArray();
        var ok = 0;
        var failed = 0;

        foreach (var job in jobs)
        {
            try
            {
                if (_services.Printing.ReprintTicket(job.TicketId, _services.Session.RequireOperatorId()).Ok)
                {
                    ok++;
                }
                else
                {
                    failed++;
                }
            }
            catch (DomainException)
            {
                failed++;
            }
        }

        ShowMessage($"补打完成：成功 {ok} 张，仍未送达 {failed} 张", isError: failed > 0);
        ReloadReprints();

        // 同上：红条要跟着变
        _services.Alerts.NotifyChanged();
    }

    /// <summary>
    /// 刷新备份状态。
    /// </summary>
    /// <remarks>
    /// 特意把"最近一份是什么时候"写出来：备份这种事最怕"以为有、其实没有"。
    /// </remarks>
    private void ReloadBackup()
    {
        var copies = YuPos.App.Diagnostics.DatabaseBackup.List(_services.Settings.App.OutputDir);

        BackupText.Text = copies.Count == 0
            ? "还没有备份 —— 点「立即备份」马上做一份"
            : $"最近备份：{copies[0].Time:yyyy-MM-dd HH:mm}　共 {copies.Count} / {YuPos.App.Diagnostics.DatabaseBackup.KeepCopies} 份";

        BackupText.Foreground = (Brush)FindResource(copies.Count == 0 ? "Danger" : "Ok");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "界面动作：失败必须原样告诉人，不能让自检面板自己崩掉。")]
    private void OnBackupNow(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = YuPos.App.Diagnostics.DatabaseBackup.Run(
                AppServices.DatabaseFile,
                _services.Settings.App.OutputDir,
                DateTime.Now);

            if (file is null)
            {
                ShowMessage("备份失败 —— 详情见运行日志", isError: true);
            }
            else
            {
                ShowMessage($"已备份到 {System.IO.Path.GetFileName(file)}", isError: false);
            }

            ReloadBackup();
        }
        catch (Exception ex)
        {
            ShowMessage($"备份失败：{ex.Message}", isError: true);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "界面动作：失败必须原样告诉人，不能让自检面板自己崩掉。")]
    private void OnOpenBackupDir(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = YuPos.App.Diagnostics.DatabaseBackup.FolderFor(_services.Settings.App.OutputDir);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowMessage($"打开备份目录失败：{ex.Message}", isError: true);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打开目录是给使用者的一次性动作：失败必须原样告诉人，不能再抛出去。")]
    private void OnOpenLogDir(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = YuPos.App.Diagnostics.AppLog.TodayDirectory
                ?? YuPos.App.Diagnostics.AppLog.Directory;

            if (string.IsNullOrEmpty(dir))
            {
                ShowMessage("日志目录不可用（写日志失败不影响收银，但出问题就查不到了）", isError: true);
                return;
            }

            // 与"打开输出目录"同样的道理：目录可能还不存在，先建出来再打开
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowMessage($"打开日志目录失败：{ex.Message}", isError: true);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打开目录是给使用者的一次性动作：失败必须原样告诉人，不能再抛出去。")]
    private void OnOpenOutputDir(object sender, RoutedEventArgs e)
    {
        try
        {
            // 目录可能还不存在（一次都没导出过诊断），先建出来再打开，
            // 否则资源管理器会弹"找不到路径"，让人以为坏了
            Directory.CreateDirectory(_services.OutputDir);
            Process.Start(new ProcessStartInfo(_services.OutputDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowMessage($"打开输出目录失败：{ex.Message}", isError: true);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "界面动作：任何失败都要在页面上说明，不能让自检面板自己崩掉。")]
    private void OnClearOrders(object sender, RoutedEventArgs e)
    {
        var total = _services.Repositories.Orders.Count();
        var pending = _services.Orders.ListPending().Count;

        if (total == 0)
        {
            ShowMessage("当前没有订单", isError: false);
            return;
        }

        // 只删未结账/已作废的：已收款的单连着流水一起删，营业额就再也对不上了
        var removable = total - (int)(total - pending);
        _ = removable;

        if (MessageBox.Show(
                $"将删除**未结账/已作废**的 {pending} 张订单（共 {total} 张）。\n\n" +
                "已收款的订单与它们的支付流水**都会保留** —— 那是账目，不能顺手点掉。\n" +
                "菜单、桌台、操作员不受影响；单号也不归零（避免与历史单号重复）。\n\n" +
                "此操作不可撤销，确定继续？",
                "清空未结账订单",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            var result = _services.ClearAllOrders();
            Reload();

            ShowMessage(
                $"已删除 {result.Deleted} 张未结账订单；保留 {result.Kept} 张（含已收款的账目）。"
                + "菜单、桌台、操作员保持不变。",
                isError: false);
        }
        catch (Exception ex)
        {
            ShowMessage($"清空订单失败：{ex.Message}", isError: true);
        }
    }

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessageText.Visibility = Visibility.Collapsed;

    /// <summary>
    /// 对账列表的一行。
    /// </summary>
    /// <remarks>
    /// 不直接绑 <c>ReconciliationProblem</c>：模板里要"标题 + 说明 + 该怎么办"三段，
    /// 而记录本身的字段名是给代码看的。多一层薄包装，模板写起来不易绑错。
    /// </remarks>
    /// <param name="TitleText">"收款待核对　Y20261115001　3号桌"</param>
    /// <param name="Message">问题是什么</param>
    /// <param name="Action">该怎么办</param>
    public sealed record ReconcileRow(string TitleText, string Message, string Action);

    /// <summary>关键步骤列表的一行</summary>
    /// <param name="TitleText">步骤 / 结论 / 时间 / 单号</param>
    /// <param name="Message">说明（含排障细节）</param>
    public sealed record StepRow(string TitleText, string Message);
}
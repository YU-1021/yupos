using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Runtime;

// 弹窗统一走 HandyControl（与其余界面同一套外观与按钮顺序）
using MessageBox = HandyControl.Controls.MessageBox;

namespace YuPos.App.Views;

/// <summary>
/// 打印队列：查看并管理厨房工单的打印状态。
/// </summary>
/// <remarks>
/// <para>
/// <b>它管什么</b>：每次「出单 / 加菜 / 退菜」向厨房送纸都会落一行工单，
/// 状态 PENDING → SUCCESS / FAIL。这里把它们整理成能筛、能看原因、能处置的队列。
/// </para>
/// <para>
/// <b>重打规则（跟着服务层走，界面只负责置灰与解释）</b>：
/// 成功的厨房单不给重打 —— 后厨会重复出菜；失败的单才是重打的对象。
/// 按钮灰掉时必须把<b>原因写出来</b>，否则收银员只会觉得"这个按钮坏了"。
/// </para>
/// <para>
/// <b>不自动重试</b>：机器不许偷偷重打（可能连出十张纸而没人知道），
/// 重打一律由人点。
/// </para>
/// </remarks>
public partial class PrintQueuePage : UserControl
{
    /// <summary>状态筛选：显示文字 → 实际值（null = 全部）</summary>
    private static readonly (string Text, string? Value)[] StatusOptions =
    [
        ("全部状态", null),
        ("待打印", Domain.Entities.TicketStatus.Pending),
        ("已打印", Domain.Entities.TicketStatus.Success),
        ("已提交未确认", Domain.Entities.TicketStatus.Unconfirmed),
        ("打印失败", Domain.Entities.TicketStatus.Fail),
        ("不再打", Domain.Entities.TicketStatus.Voided)
    ];

    private readonly AppServices _services;
    private readonly PrintQueueService _queue;
    private readonly ObservableCollection<PrintQueueRow> _rows = [];

    private bool _loading;

    public PrintQueuePage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _queue = services.PrintQueue;

        InitializeComponent();

        QueueGrid.ItemsSource = _rows;

        StatusBox.ItemsSource = StatusOptions.Select(o => o.Text).ToList();
        StatusBox.SelectedIndex = 0;

        // 打开队列页时先与打印后台对一次表：人来看的时候必须是最新状态
        // （"已提交未确认"的纸可能早就出来了，界面不能还挂着"未确认"）
        Run(() => _services.Printing.SyncSpoolerStatuses());

        // 默认近 7 天（服务层也会兜这个窗口，界面把它显示出来免得人以为"全部时间"）
    }

    /// <summary>页面显示时刷新（从别的页面切回来能看到最新的）</summary>
    private void OnLoaded(object sender, RoutedEventArgs e) => Reload();

    // ─────────────────────────── 查询 ───────────────────────────

    private void Reload()
    {
        if (_loading)
        {
            return;
        }

        _loading = true;

        try
        {
            var result = _queue.Query(BuildQuery());

            _rows.Clear();
            foreach (var row in result.Rows)
            {
                _rows.Add(row);
            }

            var totals = result.Totals;

            SummaryText.Text =
                $"共 {totals.All} 张 · 待打印 {totals.Pending} · 已打印 {totals.Success} · "
                + $"已提交未确认 {totals.Unconfirmed} · 失败 {totals.Fail} · 不再打 {totals.Voided}"
                + (totals.NeedsAttention > 0 ? $"　⚠ 有 {totals.NeedsAttention} 张要处理" : string.Empty);

            SummaryText.Foreground = (Brush)FindResource(totals.NeedsAttention > 0 ? "Danger" : "Ok");

            EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = totals.All == 0
                ? "这段时间没有打印记录。"
                : "没有符合当前筛选条件的记录（换个状态或放宽日期看看）。";

            // "已提交未确认"也要能一键补打：它多半就是没出来
            var actionable = totals.Fail + totals.Unconfirmed;
            ReprintAllButton.IsEnabled = actionable > 0;
            VoidAllButton.IsEnabled = actionable > 0;

            ShowDetail(null);
        }
        finally
        {
            _loading = false;
        }
    }

    private PrintQueueQuery BuildQuery()
    {
        var index = StatusBox.SelectedIndex < 0 ? 0 : StatusBox.SelectedIndex;

        return new PrintQueueQuery(
            StatusOptions[index].Value,
            KeywordBox.Text,
            Page: 1,
            PageSize: 200);
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        Reload();
    }

    private void OnKeywordChanged(object sender, TextChangedEventArgs e) => OnFilterChanged(sender, e);

    private void OnKeywordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Reload();
        }
    }

    /// <summary>
    /// 手动与 Windows 打印队列核对一次。
    /// </summary>
    /// <remarks>
    /// 程序会在打印后、切回窗口时、以及存在待确认工单时每 3 秒自动核对；
    /// 这个按钮是显式入口 —— 出问题时店主自己点一下，立刻知道结果。
    /// </remarks>
    private void OnSync(object sender, RoutedEventArgs e)
    {
        Run(() =>
        {
            var result = _services.Printing.SyncSpoolerStatuses();

            Reload();
            _services.Alerts.NotifyChanged();

            ShowMessage(result.Text, isError: result.Failed > 0);
        });
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        _loading = true;

        try
        {
            StatusBox.SelectedIndex = 0;
            KeywordBox.Text = string.Empty;

            var today = AppTime.Now.Date;
        }
        finally
        {
            _loading = false;
        }

        Reload();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    // ─────────────────────────── 选中与详情 ───────────────────────────

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowDetail(QueueGrid.SelectedItem as PrintQueueRow);

    private void ShowDetail(PrintQueueRow? row)
    {
        if (row is null)
        {
            DetailPanel.Visibility = Visibility.Collapsed;
            return;
        }

        DetailPanel.Visibility = Visibility.Visible;

        DetailTitle.Text = $"{row.TicketNo}　{row.OrderNo}　{row.TableText}　{row.TypeText}　{row.StatusText}";

        // **"已提交未确认"不说成失败**：那几张多半已经在打印机里等着出纸了，
        // 说成失败会有人去补打一张，厨房就收到两份同样的单。
        DetailErrText.Text = string.IsNullOrWhiteSpace(row.ErrMsg)
            ? string.Empty
            : row.IsUnconfirmed
                ? $"尚未确认（正在与打印队列核对）：{row.ErrMsg}"
                : $"失败原因：{row.ErrMsg}";
        DetailErrText.Visibility = string.IsNullOrWhiteSpace(row.ErrMsg) ? Visibility.Collapsed : Visibility.Visible;

        // 不能重打时把原因直接写出来 —— 只置灰不解释，等于让人猜
        DetailHintText.Text = row.ReprintBlockedReason ?? string.Empty;
        DetailHintText.Visibility = string.IsNullOrWhiteSpace(row.ReprintBlockedReason)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ReprintButton.IsEnabled = row.CanReprint;
        VoidButton.IsEnabled = row.CanVoid;
    }

    // ─────────────────────────── 处置 ───────────────────────────

    private void OnReprintOne(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not PrintQueueRow row)
        {
            return;
        }

        Run(() =>
        {
            var outcome = _queue.Reprint(row.Id, _services.Session.RequireOperatorId());

            ShowMessage(outcome.Ok ? $"已重打 {row.TicketNo}" : $"重打失败：{outcome.Message}",
                isError: outcome.IsProblem);
        });
    }

    private void OnVoidOne(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not PrintQueueRow row)
        {
            return;
        }

        // 默认按钮 Cancel：这是"以后不再打"的决定，误按回车不能生效
        if (MessageBox.Show(
                $"把 {row.TicketNo} 标记为「不再打」？\n\n"
                + "记录会保留（便于回溯），只是不再出现在待办里。",
                "标记不再打",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            _queue.Void(row.Id);
            ShowMessage($"{row.TicketNo} 已标记为不再打", isError: false);
        });
    }

    private void OnReprintAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                "把所有失败的单逐张重打？\n\n"
                + "打印机会逐张送纸；失败的会留在列表里并显示原因。",
                "全部重打",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            var result = _queue.ReprintAllFailed(_services.Session.RequireOperatorId());

            // 失败的逐张列出来，不要只说"有失败"
            var detail = result.Failures.Count == 0
                ? string.Empty
                : "\n\n" + string.Join("\n", result.Failures.Take(8));

            ShowMessage(result.Message + detail, isError: result.Failed > 0);
        });
    }

    private void OnVoidAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                "把所有失败的单都标记为「不再打」？\n\n"
                + "记录会保留，但不再出现在待办里。适合「这批单已经手写了」的情况。",
                "全部标记不再打",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            var count = _queue.VoidAllFailed();
            ShowMessage($"已标记 {count} 张为不再打", isError: false);
        });
    }

    private void OnPurge(object sender, RoutedEventArgs e)
    {
        var days = (int)PrintQueueService.DefaultSuccessRetention.TotalDays;

        if (MessageBox.Show(
                $"清理 {days} 天前**已打印成功**的记录？\n\n"
                + $"最近 {days} 天（含今天）的成功记录会保留 —— 那是「这张单当时打没打」的凭据。\n"
                + "待打印、失败、不再打的记录不会被清掉（那是待办，清了等于把活扔了）。\n\n"
                + "清理后无法恢复。",
                "清理历史",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            var count = _queue.ClearSuccess();
            ShowMessage($"已清理 {count} 条成功记录（{days} 天前的）", isError: false);
        });
    }

    // ─────────────────────────── 小工具 ───────────────────────────

    /// <summary>统一的动作包装：业务异常显示给人看，界面不崩</summary>
    /// <remarks>
    /// <b>成功与失败都要刷新</b>：失败往往不是"什么都没发生"，而是
    /// "这张工单已经不是刚才那个状态了"（被另一处重打过、单子已作废）。
    /// 不刷新的话，人会对着一行过期数据反复点重打。
    /// <para>
    /// 写成"先刷新、再提示"的顺序：本页的 <c>Reload</c> 本身不清消息，
    /// 但收银页的刷新会清（见 <c>CashierPage</c> 收款失败那段），
    /// 两处保持同一个顺序，改的时候不用再想一遍。
    /// </para>
    /// </remarks>
    private void Run(Action action)
    {
        try
        {
            action();
            Reload();
        }
        catch (DomainException ex)
        {
            Reload();
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }
}
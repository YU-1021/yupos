using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.App.Views;

/// <summary>
/// 收银页：挑一张挂单 → 出单到厨房 → 收款 → 打小票。
///
/// <para>
/// 左侧未结账挂单、右侧明细与合计、底部收款。
/// 本页只做"我扫顾客"（付款码被扫），所以只有扫码枪输入框，没有静态码二维码区。
/// </para>
///
/// <para>
/// <b>收银页不改单</b>：加菜退菜在订单详情页做。一页一主操作 ——
/// 收款是这一页的主操作，把改单也放进来会让"收多少钱"变得不确定。
/// </para>
///
/// <para>
/// 与点单页一样，用具名元素直接赋值而不是绑定：状态变化点少、好排查。
/// </para>
/// </summary>
public partial class CashierPage : UserControl
{
    private readonly AppServices _services;
    private readonly ObservableCollection<PendingRow> _pending = [];
    private readonly ObservableCollection<LineRow> _lines = [];

    private Order? _selected;
    private OrderLineSet? _lineSet;

    public CashierPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        PendingList.ItemsSource = _pending;
        LineList.ItemsSource = _lines;

        SimulateNotice.Visibility = _services.IsSimulating ? Visibility.Visible : Visibility.Collapsed;

        ReloadPending();
    }

    // ─────────────────────── 挂单 ───────────────────────

    /// <summary>重新加载挂单列表（开单或结算后调用）</summary>
    public void ReloadPending(long? keepSelectedId = null)
    {
        var keepId = keepSelectedId ?? _selected?.Id;

        _pending.Clear();
        foreach (var order in _services.Orders.ListPending())
        {
            _pending.Add(new PendingRow(
                order.Id,
                order.OrderNo,
                TableNumber.Display(order.TableNo),
                Money.ToYuanWithSymbol(order.TotalCent),
                order.CreatedAt,
                order));
        }

        PendingCountText.Text = $"{_pending.Count} 张挂单";
        PendingEmptyText.Visibility = _pending.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 尽量保持原来选中的那张，避免出单后列表刷新把选择弄丢
        if (keepId is { } id)
        {
            var row = _pending.FirstOrDefault(r => r.Id == id);
            if (row is not null)
            {
                PendingList.SelectedItem = row;
                return;
            }
        }

        if (_pending.Count > 0)
        {
            PendingList.SelectedIndex = 0;
        }
        else
        {
            ClearSelection();
        }
    }

    private void OnPendingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PendingList.SelectedItem is PendingRow row)
        {
            Select(row.Id);
        }
    }

    /// <summary>载入某张单的明细</summary>
    public void Select(long orderId)
    {
        var detail = _services.Orders.GetDetail(orderId);
        if (detail is null)
        {
            ShowMessage("这张单已不存在，请刷新", isError: true);
            ReloadPending();
            return;
        }

        _selected = detail.Order;
        _lineSet = detail.Lines;

        _lines.Clear();
        foreach (var line in detail.Lines.Effective.Where(l => l.EffectiveQty > 0))
        {
            _lines.Add(new LineRow(
                line.Id,
                line.DishName,
                line.EffectiveQty,
                Money.ToYuanText(line.EffectiveAmountCent),
                line.Remark,
                line.ChangeType == ItemChangeType.Add ? "加" : string.Empty));
        }

        HideMessage();
        RefreshSelection();
    }

    private void ClearSelection()
    {
        _selected = null;
        _lineSet = null;
        _lines.Clear();
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        var has = _selected is not null;

        SelectedTitleText.Text = has
            ? $"{_selected!.OrderNo}　{TableNumber.Display(_selected.TableNo)}"
            : string.Empty;

        StatusText.Text = has
            ? $"{OrderStateMachine.TextOf(_selected!.Status)}　下单 {_selected.CreatedAt}"
            : string.Empty;

        TotalText.Text = Money.ToYuanWithSymbol(_lineSet?.Summary.TotalCent ?? 0);
        ItemCountText.Text = $"{_lineSet?.Summary.QtyTotal ?? 0} 件";

        EmptySelectionText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        LineList.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => ReloadPending();

    // ─────────────────────── 打印 ───────────────────────

    private void OnPrintSlip(object sender, RoutedEventArgs e) =>
        RunPrint("出菜单", () => _services.Printing.PrintOrderSlip(
            RequireOrderId(), RequireOperator(), SlipType.Order));

    private void OnSendKitchen(object sender, RoutedEventArgs e) =>
        RunPrint("厨房出单", () => _services.Printing.SendKitchen(RequireOrderId(), RequireOperator()));

    private void OnPrintReceipt(object sender, RoutedEventArgs e) =>
        RunPrint("顾客小票", () => _services.Printing.PrintReceipt(RequireOrderId(), RequireOperator()));

    private void RunPrint(string label, Func<YuPos.Application.Printing.PrintOutcome> action)
    {
        if (_selected is null)
        {
            ShowMessage("请先选一张挂单", isError: true);
            return;
        }

        try
        {
            var outcome = action();
            ShowMessage($"{label}：{outcome.Message}", isError: !outcome.Dispatched);
        }
        catch (DomainException ex)
        {
            ShowMessage($"{label}失败：{ex.Message}", isError: true);
        }
    }

    // ─────────────────────── 收款 ───────────────────────

    private void OnCash(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            ShowMessage("请先选一张挂单", isError: true);
            return;
        }

        var amount = TotalText.Text;

        if (MessageBox.Show(
                $"确认收到现金 {amount}？\n\n订单 {_selected.OrderNo}　{TableNumber.Display(_selected.TableNo)}",
                "现金收款",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            var orderId = _selected.Id;
            var paid = _services.Orders.CheckoutCash(orderId, RequireOperator());

            // 收款成功后自动出小票：少点一次，也避免"忘了打小票"
            var printed = TryPrintReceipt(orderId);

            ReloadPending();
            ShowMessage(
                $"已收款 {Money.ToYuanWithSymbol(paid.PaidCent)}（{paid.OrderNo}）{printed}",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage($"收款失败：{ex.Message}", isError: true);
        }
    }

    private string TryPrintReceipt(long orderId)
    {
        try
        {
            var outcome = _services.Printing.PrintReceipt(orderId, RequireOperator());
            return outcome.Dispatched ? "　顾客小票已出" : $"　小票未出：{outcome.Message}";
        }
        catch (DomainException ex)
        {
            return $"　小票未出：{ex.Message}";
        }
    }

    /// <summary>
    /// 退菜（一次退 1 份）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么删（退）菜放在收银页而不是点单页</b>：
    /// 退菜是"改已经发生的事" —— 厨房可能已经做上了、钱可能已经收了。
    /// 放在收银页，旁边就是整单金额与收款按钮，退完之后金额变了多少一眼能看见；
    /// 放在点单页则会在"只是加个菜"的心智下被误点。
    /// </para>
    /// <para>
    /// 每次只退 1 份（而不是弹窗问几份）：店里退菜多是"这份不要了"，
    /// 连点几次比选数字更快；错误也能靠"撤销退菜"纠正（后续补）。
    /// </para>
    /// </remarks>
    private void OnVoidLine(object sender, RoutedEventArgs e)
    {
        if (_selected is null || sender is not Button { Tag: LineRow row })
        {
            return;
        }

        try
        {
            var updated = _services.Orders.VoidItem(_selected.Id, row.Id, qty: 1, _services.Session.RequireOperatorId());

            // 退完之后：刷新明细与合计，客人能立刻看到金额变了
            Select(_selected.Id);

            ShowMessage(
                $"已退「{row.DishName}」1 份，当前应收 {Money.ToYuanWithSymbol(updated.TotalCent)}" +
                "（记得出单到厨房通知停做）",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage($"退菜失败：{ex.Message}", isError: true);
        }
    }

    private void OnScanCollected(object sender, RoutedEventArgs e)
    {
        // 扫码收款走微信 v2 客户端（后续阶段）；在此之前给明确说明而不是静默无反应
        ShowMessage("扫码收款（微信付款码）在后续阶段接上，当前请用现金收款", isError: true);
    }

    // ─────────────────────── 辅助 ───────────────────────

    private long RequireOrderId() =>
        _selected?.Id ?? throw new DomainValidationException("请先选一张挂单");

    private long RequireOperator() => _services.Session.RequireOperatorId();

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessageText.Visibility = Visibility.Collapsed;

    /// <summary>挂单列表的一行</summary>
    public sealed record PendingRow(
        long Id,
        string OrderNo,
        string TableText,
        string TotalText,
        string CreatedAt,
        Order Order);

    /// <summary>明细的一行</summary>
    public sealed record LineRow(
        long Id,
        string DishName,
        long Qty,
        string AmountText,
        string? Remark,
        string TagText);
}

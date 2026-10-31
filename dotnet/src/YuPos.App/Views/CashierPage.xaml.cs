using System.Collections.ObjectModel;
using System.ComponentModel;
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
/// 布局与旧版一致：左侧未结账订单列表、右侧选中单的明细与合计、底部收款操作。
/// 界面检查要求「扫码输入区存在 + 没有静态码二维码区 + 购物车区存在」——
/// 本项目只做"我扫顾客"（付款码被扫），不做顾客扫店内静态码，
/// 所以这里只有扫码枪输入框，没有二维码展示区。
/// </para>
///
/// <para>
/// <b>收银页不改单</b>：加菜退菜在订单详情页做。理由是一页一主操作 ——
/// 收款是这一页的主操作，把改单也放进来会让"收多少钱"变得不确定。
/// </para>
/// </summary>
public partial class CashierPage : UserControl, INotifyPropertyChanged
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
        DataContext = this;

        PendingList.ItemsSource = _pending;
        LineList.ItemsSource = _lines;

        ReloadPending();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>未结账的挂单</summary>
    public ObservableCollection<PendingRow> Pending => _pending;

    /// <summary>选中单的明细</summary>
    public ObservableCollection<LineRow> Lines => _lines;

    public string ShopName => _services.Settings.App.ShopName;

    public string PendingCountText => $"{_pending.Count} 张挂单";

    public string SelectedTitleText => _selected is null
        ? "请从左侧选一张挂单"
        : $"{_selected.OrderNo}　{TableNumber.Display(_selected.TableNo)}";

    public string SelectedStatusText => _selected is null
        ? string.Empty
        : $"{OrderStateMachine.TextOf(_selected.Status)}　下单 {_selected.CreatedAt}";

    public string TotalText => _lineSet is null
        ? Money.ToYuanWithSymbol(0)
        : Money.ToYuanWithSymbol(_lineSet.Summary.TotalCent);

    public string ItemCountText => _lineSet is null ? "0 件" : $"{_lineSet.Summary.QtyTotal} 件";

    public Visibility HasSelection => _selected is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility EmptySelection => _selected is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>是否模拟模式（页内提示用）</summary>
    public Visibility SimulateNotice => _services.IsSimulating ? Visibility.Visible : Visibility.Collapsed;

    // ─────────────────────────── 列表 ───────────────────────────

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

        OnPropertyChanged(nameof(PendingCountText));

        // 尽量保持原来选中的那张，避免出单后列表刷新把选择弄丢
        if (keepId is { } id)
        {
            var row = _pending.FirstOrDefault(r => r.Id == id);
            PendingList.SelectedItem = row;
            if (row is not null)
            {
                return;
            }
        }

        if (_pending.Count > 0)
        {
            PendingList.SelectedIndex = 0;
        }
        else
        {
            _selected = null;
            _lineSet = null;
            _lines.Clear();
            RefreshSelection();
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

    private void OnRefresh(object sender, RoutedEventArgs e) => ReloadPending();

    private void RefreshSelection()
    {
        OnPropertyChanged(nameof(SelectedTitleText));
        OnPropertyChanged(nameof(SelectedStatusText));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(ItemCountText));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(EmptySelection));
    }

    // ─────────────────────────── 打印 ───────────────────────────

    private void OnPrintSlip(object sender, RoutedEventArgs e) =>
        RunPrint("出菜单", () => _services.Printing.PrintOrderSlip(
            RequireOrderId(), RequireOperator(), SlipType.Order));

    private void OnSendKitchen(object sender, RoutedEventArgs e) =>
        RunPrint("厨房出单", () => _services.Printing.SendKitchen(
            RequireOrderId(), RequireOperator()));

    private void OnPrintReceipt(object sender, RoutedEventArgs e) =>
        RunPrint("顾客小票", () => _services.Printing.PrintReceipt(
            RequireOrderId(), RequireOperator()));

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

    // ─────────────────────────── 收款 ───────────────────────────

    private void OnCash(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            ShowMessage("请先选一张挂单", isError: true);
            return;
        }

        var amount = TotalText;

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

            // 收款成功后自动出小票：收银员少点一次，也避免"忘了打小票"
            var printed = TryPrintReceipt(orderId);

            ReloadPending();
            ShowMessage($"已收款 {Money.ToYuanWithSymbol(paid.PaidCent)}（{paid.OrderNo}）{printed}", isError: false);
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

    private void OnScanCollected(object sender, RoutedEventArgs e)
    {
        // 扫码收款走 P6 的微信 v2 客户端；在此之前给出明确说明而不是静默无反应
        ShowMessage("扫码收款（微信付款码）在 P6 接上，当前请用现金收款", isError: true);
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    private long RequireOrderId() =>
        _selected?.Id ?? throw new DomainValidationException("请先选一张挂单");

    private long RequireOperator() => _services.Session.RequireOperatorId();

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageNote.Style = (Style)FindResource(isError ? "Note.Err" : "Note.Ok");
        MessageText.Foreground = (Brush)FindResource(isError ? "Brush.Danger" : "Brush.Success");
        MessageNote.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessageNote.Visibility = Visibility.Collapsed;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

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

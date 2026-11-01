using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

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
                line.PriceCent,
                line.Unit,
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

    /// <summary>
    /// 打消费小票。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 收银页<b>只保留这一个打印功能</b>：出菜单与出单到厨房已删除 ——
    /// 菜单不给客人打（客人不看），出单到厨房在点单页做
    /// （那里才知道这一单是"新点的"还是"加菜"，才能打对标题）。
    /// </para>
    /// <para>结算后会自动打一次，这个按钮用于漏打或顾客再要一张。</para>
    /// </remarks>
    private void OnPrintReceipt(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            ShowMessage("请先选一张挂单", isError: true);
            return;
        }

        try
        {
            var outcome = _services.Printing.PrintReceipt(
                RequireOrderId(),
                RequireOperator());

            ShowMessage(outcome.Message, isError: !outcome.Dispatched);
        }
        catch (DomainException ex)
        {
            ShowMessage($"打小票失败：{ex.Message}", isError: true);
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
    /// 连点几次比选数字更快。
    /// </para>
    /// <para>
    /// <b>但每次都要确认</b>（用户 2026-11-01 要求）：退菜直接改金额，
    /// 点错一下就是钱少了，所以确认框里要把"退掉什么、金额怎么变"摆清楚。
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
            if (!ConfirmVoid(row))
            {
                return;
            }

            var updated = _services.Orders.VoidItem(
                _selected.Id,
                row.Id,
                qty: 1,
                _services.Session.RequireOperatorId());

            // 退完之后：刷新明细与合计，客人能立刻看到金额变了
            Select(_selected.Id);

            ShowMessage(
                $"已退「{row.DishName}」1 份，当前应收 {Money.ToYuanWithSymbol(updated.TotalCent)}",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage($"退菜失败：{ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// 退菜前的确认框：把"退什么、退完什么样"先摆出来再让人按确定。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不用"确定要退吗？"这种只有一句话的确认 —— 那种确认框点久了会变成肌肉记忆，
    /// 等于没有。这里把三件事写清楚：
    /// 这一行还剩几份、这一行的金额变多少、整单应收变多少。
    /// </para>
    /// <para>
    /// 退菜<b>不打印任何单据</b>：厨房那张纸由店家自己过去拿走（用户明确要求）。
    /// </para>
    /// </remarks>
    private bool ConfirmVoid(LineRow row)
    {
        var detail = _services.Orders.GetDetail(_selected!.Id);

        // 拿不到明细时不做拦截：让 VoidItem 自己去校验并报错，避免这里悄悄放过
        if (detail is null)
        {
            return true;
        }

        var remaining = row.Qty;
        var lineAfter = Math.Max(0, remaining - 1);
        var lineAmountBefore = row.PriceCent * remaining;
        var lineAmountAfter = row.PriceCent * lineAfter;
        var totalAfter = detail.Order.TotalCent - row.PriceCent;

        var text =
            $"确定要退掉「{row.DishName}」1 {row.UnitText}吗？\n\n" +
            $"这一行：{remaining} {row.UnitText} → {lineAfter} {row.UnitText}" +
            $"（{Money.ToYuanWithSymbol(lineAmountBefore)} → {Money.ToYuanWithSymbol(lineAmountAfter)}）\n" +
            $"整单应收：{Money.ToYuanWithSymbol(detail.Order.TotalCent)} → {Money.ToYuanWithSymbol(totalAfter)}\n\n" +
            "退菜会计入留痕（谁在什么时候退的），不会打印任何单据。";

        return MessageBox.Show(
            text,
            "退菜确认",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;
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

    /// <summary>
    /// 明细的一行。
    /// </summary>
    /// <remarks>
    /// <c>PriceCent</c> 与 <c>UnitText</c> 是给退菜确认框用的：
    /// 确认框要算"退掉这 1 份少收多少"，还要写清是"1 斤"还是"1 份"。
    /// </remarks>
    public sealed record LineRow(
        long Id,
        string DishName,
        long Qty,
        long PriceCent,
        string UnitText,
        string AmountText,
        string? Remark,
        string TagText);
}
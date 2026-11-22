using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
// 弹窗统一走 HandyControl（与其余界面同一套外观与按钮顺序）
using MessageBox = HandyControl.Controls.MessageBox;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Payments;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Application.Tables;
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
    private readonly ObservableCollection<PendingRow> _takeaway = [];
    private readonly TableMapView _map;
    private readonly ObservableCollection<LineRow> _lines = [];

    private Order? _selected;
    private OrderLineSet? _lineSet;

    public CashierPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        LineList.ItemsSource = _lines;
        TakeawayList.ItemsSource = _takeaway;

        // 左栏桌台图与点菜主页是同一个控件：
        // 找单方式与店里一致 —— 客人在哪一桌，就点哪一桌，不用在单号里认
        _map = new TableMapView(_services.Tables);
        _map.TableChosen += OnTableChosen;
        MapHost.Content = _map;

        SimulateNotice.Visibility = _services.IsSimulating ? Visibility.Visible : Visibility.Collapsed;

        // 微信收款没配好时，按钮一进来就是灰的，并把原因挂在 ToolTip 上。
        // 等到人按下去才报错是不够的：忙的时候按一下没反应，只会再按一次，
        // 然后开始怀疑扫码枪坏了。
        ApplyWeChatAvailability();

        ReloadPending();
    }

    /// <summary>按"微信收款能不能用"设置按钮状态与说明</summary>
    private void ApplyWeChatAvailability()
    {
        ScanButton.IsEnabled = _services.WeChatPayReady;
        ScanButton.ToolTip = _services.WeChatPayReady ? null : _services.WeChatPayProblem;
    }

    // ─────────────────────── 挂单 ───────────────────────

    /// <summary>重新加载挂单列表（开单或结算后调用）</summary>
    /// <summary>
    /// 重新加载左侧桌台图与打包单（开单或结算后调用）。
    /// </summary>
    /// <remarks>
    /// 原来这里是"未结账挂单列表"。改成桌台图是因为收银员找单的方式和店里一致：
    /// <b>客人站在哪一桌，就点哪一桌</b> —— 不用在一串单号里认。
    /// 打包单不占桌，所以在图下面单独列一行。
    /// </remarks>
    public void ReloadPending(long? keepSelectedId = null)
    {
        var keepId = keepSelectedId ?? _selected?.Id;

        _map.Reload();

        var pending = _services.Orders.ListPending();

        // 打包单（没有桌名）在桌台图上找不到，单独列出来
        _takeaway.Clear();
        foreach (var order in pending.Where(o => string.IsNullOrEmpty(o.TableNo)))
        {
            _takeaway.Add(new PendingRow(
                order.Id, order.OrderNo, "打包带走",
                Money.ToYuanWithSymbol(order.TotalCent), order.CreatedAt, order));
        }

        TakeawayPanel.Visibility = _takeaway.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var (total, busy) = _map.Counts;
        PendingCountText.Text = total == 0
            ? "还没有桌台"
            : $"{busy} 桌有人　未结账 {pending.Count} 张";

        // 尽量保持原来选中的那张，避免出单后刷新把选择弄丢
        if (keepId is { } id && pending.Any(o => o.Id == id))
        {
            Select(id);
            return;
        }

        // 没有可保持的选择（例如单已结掉、或本来就没单）→ 把右侧清成初始态。
        // **这一步不能省**：不清的话合计栏还留着上一张单的数字，
        // 收银员会以为"这张单还在"，照着旧金额收钱。
        ClearSelection();
    }

    /// <summary>点了某张桌：有挂单就选中它收款，空闲则提示一句</summary>
    private void OnTableChosen(TableSlot slot)
    {
        if (slot.IsOccupied && slot.PendingOrderId is { } orderId)
        {
            Select(orderId);
            return;
        }

        ShowMessage($"「{slot.Table.Name}」没有未结账单，不用收款", isError: false);
    }

    private void OnTakeawayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PendingRow row })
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

        // **换单必须清掉实收框**：上一张单填过的数（比如给优惠输的 80）
        // 会留在框里顶到这一张单上（应收 200 却按 80 收），而且确认框会把它
        // 说成"优惠 120 元"——账面完全合法，钱却少收了。
        PaidBox.Clear();
        UpdateDiscountHint();

        RefreshSelection();
    }

    private void ClearSelection()
    {
        _selected = null;
        _lineSet = null;
        _lines.Clear();

        // 没选单时实收框也不该留着数：否则先输数字再选单，提示是空的但收款照旧按那个数
        PaidBox.Clear();
        UpdateDiscountHint();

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

        // 选中态一变，"让了多少"必须跟着当前这张单重算
        UpdateDiscountHint();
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

            ShowMessage(outcome.Message, isError: outcome.IsProblem);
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

        // 实收留空 = 全额；填了较小的数 = 给了优惠
        long? paidCent = null;

        if (!string.IsNullOrWhiteSpace(PaidBox.Text))
        {
            if (!Money.TryParseYuan(PaidBox.Text, out var parsed))
            {
                ShowMessage("实收金额填写有误 —— 请填数字（例如 88 或 88.50）", isError: true);
                return;
            }

            paidCent = parsed;
        }

        var pay = paidCent ?? _selected.TotalCent;
        var discount = _selected.TotalCent - pay;

        // 三项分行写清楚：收银员在按下确定前能一眼核对"应收 / 实收 / 让价"，
        // 而不是从一句"优惠 ￥120.00"里去反推自己刚才输错了哪一位
        var amountText = discount > 0
            ? $"{Money.ToYuanWithSymbol(pay)}\n\n应收 {Money.ToYuanWithSymbol(_selected.TotalCent)}"
                + $"　实收 {Money.ToYuanWithSymbol(pay)}　让价 {Money.ToYuanWithSymbol(discount)}"
            : Money.ToYuanWithSymbol(pay);

        // 默认按钮钉死 Cancel：这是收钱的动作，误按回车不能等于确认收款
        if (MessageBox.Show(
                $"确认收到现金 {amountText}？\n\n订单 {_selected.OrderNo}　{TableNumber.Display(_selected.TableNo)}",
                "现金收款",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            var orderId = _selected.Id;
            var paid = _services.Orders.CheckoutCash(orderId, RequireOperator(), paidCent);

            // 收款成功后自动出小票：少点一次，也避免"忘了打小票"
            var printed = TryPrintReceipt(orderId);

            PaidBox.Clear();
            ReloadPending();

            ShowMessage(
                $"已收款 {Money.ToYuanWithSymbol(paid.PaidCent)}（{paid.OrderNo}）{printed}",
                isError: false);
        }
        catch (DomainException ex)
        {
            // **失败也要刷新，而且先刷新再提示** ——
            // ReloadPending 选中单据时会把消息区清掉（LoadSelection 里的 HideMessage），
            // 反过来写的话提示刚显示就被抹掉，界面上什么都不剩。
            //
            // 为什么要刷新：收款失败往往不是"没成"，而是"这单已经不是待结账了" ——
            // 刚在另一处结算过、或者上一次点击其实已经成功、或者单据已被作废。
            // 不刷新的话列表里它还在，收银员会一直点、一直失败，
            // 而真正发生的状态变化一次都看不到。
            ReloadPending();
            ShowMessage($"收款失败：{ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// 实收金额一变就重算"让了多少"，让收银员随时看得见差价。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只做提示、不做拦截：填错了要等到点收款才报错，
    /// 因为在输入过程中不断弹错误会很烦（还没输完就说不对）。
    /// </para>
    /// <para>
    /// <b>换单时也要重算</b>（见 <see cref="RefreshSelection"/>）：
    /// 这段逻辑原来只挂在"实收框变了"事件上，于是换一张单之后提示还留着
    /// 上一张单的"优惠 ￥xx"，而收款用的是框里的旧数字 —— 两者一起把人骗过去。
    /// </para>
    /// </remarks>
    private void OnPaidChanged(object sender, TextChangedEventArgs e) => UpdateDiscountHint();

    /// <summary>按"当前选中的单 + 实收框"重算差价提示（无参版本，供换单时调用）</summary>
    private void UpdateDiscountHint()
    {
        if (_selected is null)
        {
            DiscountText.Text = string.Empty;
            return;
        }

        if (string.IsNullOrWhiteSpace(PaidBox.Text))
        {
            DiscountText.Text = "（留空 = 全额）";
            return;
        }

        if (!Money.TryParseYuan(PaidBox.Text, out var parsed))
        {
            DiscountText.Text = "（金额格式不对）";
            return;
        }

        var discount = _selected.TotalCent - parsed;

        DiscountText.Text = discount switch
        {
            > 0 => $"优惠 {Money.ToYuanWithSymbol(discount)}",
            0 => "无优惠",
            _ => $"超出 {Money.ToYuanWithSymbol(-discount)}（多收的是找零）"
        };
    }

    private string TryPrintReceipt(long orderId)
    {
        try
        {
            var outcome = _services.Printing.PrintReceipt(orderId, RequireOperator());
            // **只有全部送达才敢说"已出"**：原来这里判断的是一个恒为 true 的字段，
            // 于是漏打也照样显示"顾客小票已出" —— 用户反馈的正是这个。
            return outcome.Ok ? "　顾客小票已出" : $"　小票未出：{outcome.Message}";
        }
        catch (DomainException ex)
        {
            return $"　小票未出：{ex.Message}";
        }
    }

    /// <summary>
    /// 退菜。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么删（退）菜放在收银页而不是点菜明细页</b>：
    /// 退菜是"改已经发生的事" —— 厨房可能已经做上了、钱可能已经收了。
    /// 放在收银页，旁边就是整单金额与收款按钮，退完之后金额变了多少一眼能看见；
    /// 放在点菜明细页则会在"只是加个菜"的心智下被误点。
    /// </para>
    /// <para>
    /// <b>数量由用户选</b>（用户 2026-11-01 要求"多份的无法选择数量，请优化"）：
    /// 每行带一个数量下拉（1..这一行的份数），默认 1。
    /// 原先固定"退 1 份"，点了 5 份要退 3 份就得连点三次，又慢又容易多点。
    /// </para>
    /// <para>
    /// <b>但每次都要确认</b>：退菜直接改金额，点错一下就是钱少了，
    /// 所以确认框里要把"退几份、金额怎么变"摆清楚。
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
            // 兜一层：下拉框里的值不可能是 0 或超过数量，但外部改数据后以防万一
            var qty = Math.Max(1, Math.Min(row.VoidQty, row.Qty));

            if (!ConfirmVoid(row, qty))
            {
                return;
            }

            var updated = _services.Orders.VoidItem(
                _selected.Id,
                row.Id,
                qty,
                _services.Session.RequireOperatorId());

            // 退完之后：刷新明细与合计，客人能立刻看到金额变了
            Select(_selected.Id);

            ShowMessage(
                $"已退「{row.DishName}」{qty} {row.UnitText}，当前应收 {Money.ToYuanWithSymbol(updated.TotalCent)}",
                isError: false);
        }
        catch (DomainException ex)
        {
            // 同收款：退菜失败多半是"这一行已经被改过了"（并发退菜、已整单作废、
            // 或者剩下的数量不够退）。先按库里的真值刷新明细与合计，再报原因 ——
            // 客人正盯着右上角的金额，不能让它停在过期数字上。
            ReloadPending();
            ShowMessage($"退菜失败：{ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// 退菜前的确认框：把"退什么、退几份、退完什么样"先摆出来再让人按确定。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不用"确定要退吗？"这种只有一句话的确认 —— 那种确认框点久了会变成肌肉记忆，
    /// 等于没有。这里把三件事写清楚：
    /// <b>退几份</b>、这一行的金额变多少、整单应收变多少。
    /// </para>
    /// <para>
    /// 退菜<b>不打印任何单据</b>：厨房那张纸由店家自己过去拿走（用户明确要求）。
    /// </para>
    /// </remarks>
    private bool ConfirmVoid(LineRow row, long qty)
    {
        var detail = _services.Orders.GetDetail(_selected!.Id);

        // 拿不到明细时不做拦截：让 VoidItem 自己去校验并报错，避免这里悄悄放过
        if (detail is null)
        {
            return true;
        }

        var lineAfter = Math.Max(0, row.Qty - qty);
        var lineAmountBefore = row.PriceCent * row.Qty;
        var lineAmountAfter = row.PriceCent * lineAfter;
        var totalAfter = detail.Order.TotalCent - (row.PriceCent * qty);

        // 全退时说得更明确：这一行会从明细里消失
        var tail = lineAfter == 0
            ? "这一行会从明细里消失（小票上不再出现这道菜）。"
            : "退菜会计入留痕（谁在什么时候退的），不会打印任何单据。";

        var text =
            $"确定要退掉「{row.DishName}」{qty} {row.UnitText}吗？\n\n" +
            $"这一行：{row.Qty} {row.UnitText} → {lineAfter} {row.UnitText}" +
            $"（{Money.ToYuanWithSymbol(lineAmountBefore)} → {Money.ToYuanWithSymbol(lineAmountAfter)}）\n" +
            $"整单应收：{Money.ToYuanWithSymbol(detail.Order.TotalCent)} → {Money.ToYuanWithSymbol(totalAfter)}\n\n" +
            tail;

        return MessageBox.Show(
            text,
            "退菜确认",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    /// <summary>
    /// 扫码收款：扫顾客手机上的付款码，从顾客微信扣钱。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这里是 <c>async void</c>，这是 WPF 事件处理器唯一正确的写法</b>：
    /// 里面要等网络、要轮询最长 45 秒，同步写会把界面卡死（收银员以为程序崩了，
    /// 会去强杀 —— 而那正好落在"钱扣了、账没落"的窗口里）。
    /// </para>
    /// <para>
    /// 三条纪律：
    /// </para>
    /// <list type="number">
    ///   <item><b>先拦未配置</b>：没填商户号就别发请求，直接说清去哪填。</item>
    ///   <item><b>按钮全程禁用</b>：一轮收款没结束前不许再发，否则同一单会被下两次。</item>
    ///   <item><b><c>finally</c> 里恢复</b>：中途抛异常也不能让按钮永远灰着。</item>
    /// </list>
    /// <para>
    /// <b>五档结果必须分开显示</b>，尤其 <see cref="CollectStatus.PaidNotSettled"/>：
    /// 那是"微信说钱已收到、但我们这边结账没写进库"，此时<b>绝对不能重收</b>，
    /// 否则同一个顾客被扣两次。
    /// </para>
    /// </remarks>
    private async void OnScanCollected(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            ShowMessage("请先选一张挂单", isError: true);
            return;
        }

        if (!_services.WeChatPayReady)
        {
            // 未配置时把原因直接说出来，并指向设置页 —— 别只写"不可用"
            ShowMessage(_services.WeChatPayProblem, isError: true);
            return;
        }

        var authCode = ScanInput.Text.Trim();

        if (authCode.Length == 0)
        {
            ShowMessage("先扫顾客的付款码（或手动输入 18 位数字）再点收款", isError: true);
            ScanInput.Focus();
            return;
        }

        var orderId = _selected.Id;

        ScanButton.IsEnabled = false;

        try
        {
            ShowMessage("正在向微信发起扣款…", isError: false);

            var result = await _services.Payments.CollectAsync(
                orderId,
                authCode,
                RequireOperator(),
                progress: message => ShowMessage(message, isError: false));

            // 无论成败都要刷新：这一单的状态可能已经变了（结账 / 撤销 / 待核对）
            ReloadPending();
            ScanInput.Clear();

            ShowMessage(result.Message, isError: result.Status is not CollectStatus.Paid);

            if (result.Status == CollectStatus.PaidNotSettled)
            {
                // 最危险的一档：钱在微信手里、账上没落。必须用模态框挡住，
                // 不能让它随下一次扫码被顶掉。
                MessageBox.Show(
                    result.Message + "\n\n**不要重新收款**。请先到微信商户后台核对这一单，"
                    + "然后联系技术支持把账补上。",
                    "微信已扣款但未落账",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (DomainException ex)
        {
            ReloadPending();
            ShowMessage($"扫码收款失败：{ex.Message}", isError: true);
        }
        finally
        {
            ApplyWeChatAvailability();
            ScanInput.Focus();
        }
    }

    /// <summary>
    /// 扫码框里按回车（扫码枪扫完会自带回车）。
    /// </summary>
    /// <remarks>
    /// 这个框原来**没有任何 handler**：收银员对着它扫、或手输后回车，界面毫无反应
    /// （而旁边「扫码收款」按钮反倒有提示），于是人会反复扫、以为扫码枪坏了。
    /// 现在走同一个入口、给同一句话。
    /// </remarks>
    private void OnScanInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        OnScanCollected(sender, e);
        ScanInput.Clear();
        ScanInput.Focus();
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
    /// <para>
    /// <c>PriceCent</c> 与 <c>UnitText</c> 是给退菜确认框用的：
    /// 确认框要算"退掉这些少收多少"，还要写清是"1 斤"还是"1 份"。
    /// </para>
    /// <para>
    /// <b>这里刻意用可变类而不是 record</b>：<see cref="VoidQty"/> 要跟下拉框双向绑定，
    /// 用户选了几份得能写回来（record 的 init-only 属性做不到）。
    /// </para>
    /// </remarks>
    public sealed class LineRow
    {
        public LineRow(long id, string dishName, long qty, long priceCent, string unitText, string amountText, string? remark, string tagText)
        {
            Id = id;
            DishName = dishName;
            Qty = qty;
            PriceCent = priceCent;
            UnitText = unitText;
            AmountText = amountText;
            Remark = remark;
            TagText = tagText;

            // 退菜数量下拉：1 到"这一行还剩几份"。默认 1（最常见的"这份不要了"）
            VoidOptions = [.. Enumerable.Range(1, (int)Math.Max(1, qty)).Select(i => (long)i)];
            VoidQty = 1;
        }

        public long Id { get; }

        public string DishName { get; }

        /// <summary>这一行当前的数量（退菜的上限）</summary>
        public long Qty { get; }

        public long PriceCent { get; }

        public string UnitText { get; }

        public string AmountText { get; }

        public string? Remark { get; }

        public string TagText { get; }

        /// <summary>可选的退菜数量（1..这一行的数量）</summary>
        public IReadOnlyList<long> VoidOptions { get; }

        /// <summary>用户选中的退菜数量（下拉框双向绑定到它）</summary>
        public long VoidQty { get; set; }
    }
}
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.Application.Orders;
using YuPos.Domain.Orders;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.App.Views;

/// <summary>
/// 订单管理：按营业日区间 / 状态 / 关键字查单，看明细，补打小票，作废。
///
/// <para>
/// <b>一页一主操作</b>：这一页的主操作是"查询"。
/// 加菜退菜在收银页做 —— 放在这里会让人以为"改完这里就生效了"，
/// 而改单必须落到收银台的账上。
/// </para>
///
/// <para>
/// <b>汇总口径</b>：显示的是<b>整个筛选范围</b>的合计，不是当前页。
/// 界面上把"共 N 单"写在页码旁边，就是为了让人一眼看出这个数是全范围的。
/// </para>
/// </summary>
public partial class OrdersPage : UserControl
{
    private readonly AppServices _services;
    private readonly ObservableCollection<OrderRow> _rows = [];
    private readonly ObservableCollection<DetailRow> _detail = [];

    private int _page = 1;
    private long _selectedId;

    public OrdersPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        OrderGrid.ItemsSource = _rows;
        DetailList.ItemsSource = _detail;

        StatusBox.ItemsSource = StatusOptions;
        StatusBox.SelectedIndex = 0;

        SetRange(BizDay(), BizDay());
        Reload();
    }

    /// <summary>状态筛选项。<c>null</c> = 不限</summary>
    private static IReadOnlyList<StatusOption> StatusOptions { get; } =
    [
        new(null, "不限"),
        new(OrderStatus.Pending, "未结账"),
        new(OrderStatus.Paid, "已结账"),
        new(OrderStatus.Cancelled, "已作废")
    ];

    // ─────────────────────── 查询 ───────────────────────

    /// <summary>
    /// 当前营业日（凌晨切点之前算前一天）。
    /// </summary>
    /// <remarks>
    /// 用营业日而不是自然日：凌晨 1 点查"今天"时，看到的应该是还没打烊的这一场，
    /// 而不是"新的一天只有一桌"。
    /// </remarks>
    private DateOnly BizDay() =>
        DateOnly.FromDateTime(BizCalendar.BizDayStart(
            DateTime.Now,
            _services.Settings.App.BizDayCutHour));

    private OrderQuery BuildQuery() => new(
        DateOnly.FromDateTime(FromPicker.SelectedDate ?? DateTime.Today),
        DateOnly.FromDateTime(ToPicker.SelectedDate ?? DateTime.Today),
        (StatusBox.SelectedItem as StatusOption)?.Value,
        string.IsNullOrWhiteSpace(KeywordBox.Text) ? null : KeywordBox.Text.Trim(),
        _page);

    private void Reload()
    {
        // 起止反了就直接对调：让人先看到结果、再自己改回去，比弹一句"日期不对"友好
        if (FromPicker.SelectedDate > ToPicker.SelectedDate)
        {
            (FromPicker.SelectedDate, ToPicker.SelectedDate) = (ToPicker.SelectedDate, FromPicker.SelectedDate);
        }

        var result = _services.Orders.Query(BuildQuery());

        _page = result.Page;

        _rows.Clear();
        foreach (var order in result.Rows)
        {
            _rows.Add(new OrderRow(
                order.Id,
                order.OrderNo,
                TableText(order.TableNo),
                Money.ToYuanText(order.TotalCent),
                StatusText(order.Status),
                PayText(order),
                ShortTime(order.CreatedAt)));
        }

        SummaryText.Text =
            // 「合计」不含作废单：作废的那张根本没发生过，
            // 算进去会出现"合计 180、已收 80"，差额看着像短款
            $"共 {result.Totals.OrderCount} 单　合计 {Money.ToYuanWithSymbol(result.Totals.TotalCent)}（不含作废）"
            + $"　已收 {Money.ToYuanWithSymbol(result.Totals.PaidCent)}"
            + (result.Totals.DiscountCent > 0
                ? $"　让价 {Money.ToYuanWithSymbol(result.Totals.DiscountCent)}"
                : string.Empty)
            + $"　待结 {result.Totals.PendingCount}　作废 {result.Totals.CancelledCount}";

        PageText.Text = result.PageText;
        PrevButton.IsEnabled = result.HasPrevious;
        NextButton.IsEnabled = result.HasNext;

        // 换页或换条件之后原来选中的可能已经不在这页了
        if (_selectedId != 0 && !_rows.Any(r => r.Id == _selectedId))
        {
            _selectedId = 0;
            _detail.Clear();
            DetailTitle.Text = "明细（先选一张单）";
            DetailTotalText.Text = string.Empty;
        }

        RefreshButtons();
    }

    private void RefreshButtons()
    {
        var selected = _rows.FirstOrDefault(r => r.Id == _selectedId);

        CancelButton.IsEnabled = selected is not null && selected.CanCancel;
        ReprintButton.IsEnabled = _selectedId != 0;
    }

    private void OnSearch(object sender, RoutedEventArgs e)
    {
        _page = 1;
        _selectedId = 0;
        HideMessage();
        Reload();
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        SetRange(BizDay(), BizDay());
        StatusBox.SelectedIndex = 0;
        KeywordBox.Text = string.Empty;
        OnSearch(sender, e);
    }

    /// <summary>
    /// 快捷区间。<c>Tag</c> 认区间，不认按钮下标 ——
    /// 按顺序写死下标的话，以后调整按钮顺序就会悄悄错位。
    /// </summary>
    private void OnToday(object sender, RoutedEventArgs e)
    {
        var today = BizDay();

        var (from, to) = ((sender as Button)?.Tag as string) switch
        {
            "yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "last7" => (today.AddDays(-6), today),
            "month" => (new DateOnly(today.Year, today.Month, 1), today),
            _ => (today, today)
        };

        SetRange(from, to);
        OnSearch(sender, e);
    }

    private void SetRange(DateOnly from, DateOnly to)
    {
        FromPicker.SelectedDate = from.ToDateTime(TimeOnly.MinValue);
        ToPicker.SelectedDate = to.ToDateTime(TimeOnly.MinValue);
    }

    private void OnPrevPage(object sender, RoutedEventArgs e)
    {
        _page--;
        Reload();
    }

    private void OnNextPage(object sender, RoutedEventArgs e)
    {
        _page++;
        Reload();
    }

    // ─────────────────────── 明细 ───────────────────────

    private void OnOrderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OrderGrid.SelectedItem is not OrderRow row)
        {
            return;
        }

        _selectedId = row.Id;
        LoadDetail(row.Id);
        RefreshButtons();
    }

    private void LoadDetail(long orderId)
    {
        _detail.Clear();

        var detail = _services.Orders.GetDetail(orderId);
        if (detail is null)
        {
            DetailTitle.Text = "这张单已不存在，请重新查询";
            DetailTotalText.Text = string.Empty;
            return;
        }

        var order = detail.Order;

        // 0 = 开台时选了「不限」，不显示人数（与小票口径一致）
        var people = order.PeopleCount > 0 ? $"　{order.PeopleCount} 人" : string.Empty;

        DetailTitle.Text =
            $"{order.OrderNo}　{TableText(order.TableNo)}{people}　{StatusText(order.Status)}"
            + (string.IsNullOrWhiteSpace(order.CancelReason) ? string.Empty : $"（原因：{order.CancelReason}）");

        foreach (var line in detail.Lines.Lines.Where(l => l.EffectiveQty > 0 || l.IsVoid))
        {
            _detail.Add(new DetailRow(
                line.DishName,
                string.IsNullOrWhiteSpace(line.Remark) ? string.Empty : $"备注：{line.Remark}",
                ChangeText(line),
                $"{line.EffectiveQty}{line.Unit}",
                Money.ToYuanText(line.EffectiveAmountCent)));
        }

        DetailTotalText.Text =
            $"合计 {Money.ToYuanWithSymbol(order.TotalCent)}"
            + (order.PaidCent > 0 ? $"　已收 {Money.ToYuanWithSymbol(order.PaidCent)}" : string.Empty)
            + (string.IsNullOrWhiteSpace(order.PaidAt) ? string.Empty : $"　结单 {order.PaidAt}");
    }

    private static string ChangeText(OrderLine line) => line.ChangeType switch
    {
        ItemChangeType.Add => "加菜",
        ItemChangeType.Void => "退菜",
        _ => line.IsVoid ? "已退" : string.Empty
    };

    // ─────────────────────── 操作 ───────────────────────

    private void OnReprint(object sender, RoutedEventArgs e)
    {
        if (_selectedId == 0)
        {
            ShowMessage("请先选一张单");
            return;
        }

        try
        {
            var outcome = _services.Printing.PrintReceipt(_selectedId, _services.Session.RequireOperatorId());

            ShowMessage(outcome.Message, isError: outcome.IsProblem);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_rows.FirstOrDefault(r => r.Id == _selectedId) is not { } row)
        {
            ShowMessage("请先选一张单");
            return;
        }

        // 作废必须写明原因：事后要能查清"这单为什么不算了"
        var dialog = new TextInputDialog(
            $"作废 {row.OrderNo}",
            "请写作废原因（会留档，事后可查）。",
            string.Empty)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _services.Orders.Cancel(_selectedId, dialog.Value, _services.Session.RequireOperatorId());

            ShowMessage($"已作废 {row.OrderNo}", isError: false);
            LoadDetail(_selectedId);
            Reload();
        }
        catch (DomainException ex)
        {
            // 作废失败通常意味着"这单已经不能作废了"（已收款、已被别处作废）。
            // 先刷新明细与列表再报原因：否则人对着一个过期状态反复点作废，
            // 越点越困惑，而单子的真实状态一次都没显示出来。
            LoadDetail(_selectedId);
            Reload();
            ShowMessage(ex.Message);
        }
    }

    // ─────────────────────── 辅助 ───────────────────────

    /// <summary>不含年份的短时间：同一页里的单几乎都在同一年，"2026-" 只是占地方</summary>
    private static string ShortTime(string? timestamp) =>
        timestamp is { Length: >= 16 } ? timestamp[5..16] : timestamp ?? string.Empty;

    private static string TableText(string? tableNo) =>
        string.IsNullOrWhiteSpace(tableNo) ? "打包" : $"{tableNo} 号桌";

    private static string StatusText(string status) => status switch
    {
        OrderStatus.Pending => "未结账",
        OrderStatus.Paid => "已结账",
        OrderStatus.Making => "制作中",
        OrderStatus.Done => "已完成",
        OrderStatus.Cancelled => "已作废",
        _ => status
    };

    private static string PayText(Order order) => order.PayMethod switch
    {
        PaymentMethod.Cash => "现金",
        PaymentMethod.WxMicropay => "微信",
        PaymentMethod.LegacyWxStaticManual => "微信",
        _ => string.Empty
    };

    private void ShowMessage(string message, bool isError = true)
    {
        MessageText.Text = message;
        MessageText.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    private void HideMessage()
    {
        MessageText.Text = string.Empty;
        MessageText.Visibility = Visibility.Collapsed;
    }

    /// <summary>状态筛选项</summary>
    /// <param name="Value">状态值；null = 不限</param>
    /// <param name="Display">下拉里显示的文字</param>
    public sealed record StatusOption(string? Value, string Display);

    /// <summary>订单列表的一行</summary>
    /// <remarks>
    /// <c>CanCancel</c> 单独给出来：只有<b>未结账</b>的单能作废。
    /// 已收钱的单要先退款，不然账就不平了 —— 这一条由服务层强制，界面只是提前变灰。
    /// </remarks>
    public sealed record OrderRow(
        long Id,
        string OrderNo,
        string TableText,
        string AmountText,
        string StatusText,
        string PayText,
        string CreatedText)
    {
        public bool CanCancel => StatusText == "未结账";
    }

    /// <summary>明细的一行</summary>
    public sealed record DetailRow(
        string DishText,
        string RemarkText,
        string ChangeText,
        string QtyText,
        string AmountText);
}

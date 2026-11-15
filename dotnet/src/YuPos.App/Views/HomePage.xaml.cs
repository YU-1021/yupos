using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YuPos.App.Navigation;
using YuPos.App.Services;
using YuPos.Application.Tables;

namespace YuPos.App.Views;

/// <summary>
/// 点菜：桌台图。
///
/// <para>
/// 绿=空闲、红=有人。点绿桌问人数后进点菜明细页开新台；点红桌直接进点菜明细页加菜。
/// </para>
///
/// <para>
/// <b>为什么点红桌是"进点菜明细"而不是"进订单详情"</b>：
/// 店里最高频的动作是"这桌再加两个菜"，直接落在能加菜的地方最省事。
/// 要看整单、要退菜、要结账，走收银页 —— 那里有完整的账目上下文。
/// </para>
/// </summary>
public partial class HomePage : UserControl
{
    private readonly TableMapView _map;

    private readonly AppServices _services;

    public HomePage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _services = services;

        InitializeComponent();

        _map = new TableMapView(services.Tables);
        _map.TableChosen += OnTableChosen;
        MapHost.Content = _map;

        Reload();
    }

    /// <summary>用户点了某张桌（带上桌名/人数/订单，供导航到点菜明细）</summary>
    public event Action<OrderSession>? TableChosen;

    /// <summary>重新加载桌台图</summary>
    public void Reload()
    {
        _map.Reload();

        var (total, busy) = _map.Counts;
        SummaryText.Text = total == 0
            ? string.Empty
            : $"共 {total} 桌，空闲 {total - busy}，有人 {busy}";

        ReloadTakeawayHint();
    }

    /// <summary>
    /// 桌台图上看不见打包单 —— 在这儿单独提示"还挂着几张"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 打包不占桌，所以不进桌台图（那是设计）。但它的<b>全部入口原来只在收款页</b>：
    /// 服务员在点单页看完桌台就走，挂着的打包单无人提醒，容易漏做。
    /// </para>
    /// <para>只显示提示、不再画卡片：画进去会让人以为有张"看不见的桌"。</para>
    /// </remarks>
    private void ReloadTakeawayHint()
    {
        var count = _services.Orders.ListPending()
            .Count(o => string.IsNullOrWhiteSpace(o.TableNo));

        TakeawayHint.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TakeawayHintText.Text = $"还有 {count} 张打包单挂着（点这里去收款页看）";
    }

    private void OnTakeawayHintClick(object sender, MouseButtonEventArgs e) =>
        TakeawayHintClick?.Invoke();

    /// <summary>用户点了"还有 N 张打包单挂着"</summary>
    public event Action? TakeawayHintClick;

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    private void OnTableChosen(TableSlot slot)
    {
        if (slot.IsOccupied && slot.PendingOrderId is { } orderId)
        {
            // 有客 → 直接去加菜
            TableChosen?.Invoke(OrderSession.AddTo(orderId));
            return;
        }

        // 空闲 → 问人数 → 开新台
        var dialog = new PeopleCountDialog(slot.Table.Name) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        TableChosen?.Invoke(OrderSession.NewTable(slot.Table.Name, dialog.PeopleCount));
    }

    private void OnTakeaway(object sender, RoutedEventArgs e)
    {
        var dialog = new PeopleCountDialog("打包带走") { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        // 打包单不占桌，桌名为空
        TableChosen?.Invoke(OrderSession.NewTable(string.Empty, dialog.PeopleCount));
    }
}

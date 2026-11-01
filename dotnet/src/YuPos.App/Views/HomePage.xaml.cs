using System.Windows;
using System.Windows.Controls;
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

    public HomePage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        InitializeComponent();

        _map = new TableMapView(new TableService(services.Repositories));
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
    }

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

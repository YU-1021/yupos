using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Navigation;
using YuPos.App.Services;
using YuPos.Application.Tables;

namespace YuPos.App.Views;

/// <summary>
/// 主页：桌台图。
///
/// <para>
/// 绿=空闲、红=有人。点绿桌问人数后进点单页开新台；点红桌直接进点单页加菜。
/// </para>
///
/// <para>
/// <b>为什么点红桌是"进点单页"而不是"进订单详情"</b>：
/// 店里最高频的动作是"这桌再加两个菜"，直接落在能加菜的地方最省事。
/// 要看整单、要退菜、要结账，走收银页 —— 那里有完整的账目上下文。
/// </para>
/// </summary>
public partial class HomePage : UserControl
{
    private readonly AppServices _services;
    private readonly TableService _tables;
    private readonly ObservableCollection<AreaView> _areas = [];

    public HomePage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _tables = new TableService(services.Repositories);

        InitializeComponent();

        AreaList.ItemsSource = _areas;
        Reload();
    }

    /// <summary>用户点了某张桌（桌名 + 是否有人 + 订单 id）</summary>
    public event Action<OrderSession>? TableChosen;

    /// <summary>重新加载桌台图</summary>
    public void Reload()
    {
        _areas.Clear();

        var groups = _tables.Map();
        foreach (var group in groups)
        {
            _areas.Add(new AreaView(
                group.Area,
                [.. group.Slots.Select(ToSlotView)]));
        }

        var total = groups.Sum(g => g.Slots.Count);
        var busy = groups.Sum(g => g.Slots.Count(s => s.IsOccupied));

        EmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = total == 0
            ? string.Empty
            : $"共 {total} 桌，空闲 {total - busy}，有人 {busy}";
    }

    private SlotView ToSlotView(TableSlot slot)
    {
        var free = (Brush)FindResource("TableFree");
        var freeText = (Brush)FindResource("TableFreeText");
        var busy = (Brush)FindResource("TableBusy");
        var busyText = (Brush)FindResource("TableBusyText");

        var hint = slot.IsOccupied
            // 有人时显示人数与开台时间：服务员一眼能看出这桌坐多久了
            ? $"{slot.GuestCount}人 {ShortTime(slot.OpenedAt)}"
            : "空闲";

        return new SlotView(
            slot.Table,
            slot.PendingOrderId,
            slot.IsOccupied,
            slot.IsOccupied ? busy : free,
            slot.IsOccupied ? busyText : freeText,
            hint);
    }

    private static string ShortTime(string? dateTime)
    {
        // "2026-11-01 19:30:00" → "19:30"
        if (string.IsNullOrEmpty(dateTime) || dateTime.Length < 16)
        {
            return string.Empty;
        }

        return dateTime.Substring(11, 5);
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    private void OnTableClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SlotView slot })
        {
            return;
        }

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

    /// <summary>桌台图上的一个桌位（含配色与提示文案）</summary>
    public sealed record SlotView(
        Domain.Entities.DiningTable Table,
        long? PendingOrderId,
        bool IsOccupied,
        Brush Background,
        Brush Foreground,
        string Hint);

    /// <summary>一个区域</summary>
    public sealed record AreaView(string Area, IReadOnlyList<SlotView> Slots);
}

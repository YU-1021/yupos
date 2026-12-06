using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.Application.Tables;

namespace YuPos.App.Views;

/// <summary>
/// 桌台图：点菜主页与收银页共用的那一块。
///
/// <para>
/// <b>为什么抽成控件而不是各写一份</b>：两处必须是同一份代码 ——
/// 各写一份迟早会出现"点菜页点得动、收银页点不动"，
/// 或者颜色含义不一致（一边绿=空闲、另一边绿=有人）。
/// </para>
///
/// <para>
/// 占用状态由<b>未结账单</b>推导（见 <see cref="TableService.Map"/>），
/// 所以图上显示"有人"就一定有单可收，反之亦然，不可能不一致。
/// </para>
/// </summary>
public partial class TableMapView : UserControl
{
    private readonly TableService _tables;
    private readonly ObservableCollection<AreaView> _areas = [];

    public TableMapView(TableService tables)
    {
        _tables = tables ?? throw new ArgumentNullException(nameof(tables));

        InitializeComponent();
        AreaList.ItemsSource = _areas;
    }

    /// <summary>
    /// 点了某张桌。
    /// </summary>
    /// <remarks>
    /// 参数是那一桌的完整信息（含挂单 id），由调用方决定"点了之后干什么"——
    /// 点菜页是"空闲就开台、有人就加菜"，收银页是"有单就选它收款"。
    /// 桌台图本身不该知道这些业务差别。
    /// </remarks>
    public event Action<TableSlot>? TableChosen;

    /// <summary>统计：总桌数 / 有人桌数（调用方做汇总文案用）</summary>
    public (int Total, int Busy) Counts { get; private set; }

    /// <summary>重新加载</summary>
    public void Reload()
    {
        _areas.Clear();

        var groups = _tables.Map();
        foreach (var group in groups)
        {
            _areas.Add(new AreaView(group.Area, [.. group.Slots.Select(ToSlotView)]));
        }

        var total = groups.Sum(g => g.Slots.Count);
        var busy = groups.Sum(g => g.Slots.Count(s => s.IsOccupied));
        Counts = (total, busy);

        EmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private SlotView ToSlotView(TableSlot slot)
    {
        // 人数 0 = 开台时选了「不限」：只显示开台时间，不写"0人" ——
        // 桌台图上"0人 19:30"会让人以为这桌没人坐着却挂着单
        var hint = slot.IsOccupied
            ? (slot.GuestCount > 0
                ? $"{slot.GuestCount}人 {TimeShort.Of(slot.OpenedAt)}"
                : TimeShort.Of(slot.OpenedAt))
            : "空闲";

        return new SlotView(
            slot,
            slot.Table.Name,
            slot.IsOccupied ? (Brush)FindResource("TableBusy") : (Brush)FindResource("TableFree"),
            slot.IsOccupied ? (Brush)FindResource("TableBusyText") : (Brush)FindResource("TableFreeText"),
            hint);
    }

    private void OnTableClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SlotView slot })
        {
            TableChosen?.Invoke(slot.Slot);
        }
    }

    /// <summary>桌台图上的一个桌位</summary>
    public sealed record SlotView(TableSlot Slot, string TableName, Brush Background, Brush Foreground, string Hint);

    /// <summary>一个区域</summary>
    public sealed record AreaView(string Area, IReadOnlyList<SlotView> Slots);
}

/// <summary>把"2026-11-01 19:30:00"缩成"19:30"（桌台图上只要时间）</summary>
internal static class TimeShort
{
    public static string Of(string? dateTime)
    {
        if (string.IsNullOrEmpty(dateTime) || dateTime.Length < 16)
        {
            return string.Empty;
        }

        return dateTime.Substring(11, 5);
    }
}

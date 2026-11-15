using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
// 弹窗统一走 HandyControl（与其余界面同一套外观与按钮顺序）
using MessageBox = HandyControl.Controls.MessageBox;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Tables;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.App.Views;

/// <summary>
/// 桌台管理：分区域维护桌台。
///
/// <para>
/// 区域用可编辑下拉：内置"大厅""房间"两个起点，店主也能自己填"二楼""外摆"之类。
/// 不把区域做成固定的两项，是因为店面的分区方式各家不同，
/// 写死会逼着店主去想"我这算大厅还是房间"。
/// </para>
/// </summary>
public partial class TableAdminPage : UserControl
{
    private readonly TableService _tables;
    private readonly ObservableCollection<TableRow> _rows = [];

    private string _currentArea = TableArea.Hall;

    public TableAdminPage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _tables = services.Tables;

        InitializeComponent();

        TableGrid.ItemsSource = _rows;
        Reload();
    }

    /// <summary>重新加载区域与桌台</summary>
    public void Reload()
    {
        // 桌台的真相在文件里：把路径摊在界面上，店主才知道该改哪个文件
        ConfigFileText.Text = $"配置文件：{_tables.ConfigPath}　（用记事本改完保存，点右边「重新读取文件」即可生效，不用重启）";

        var areas = _tables.Areas().ToList();

        // 没有桌台时也要能看到内置两个区域，否则第一次进来无从下手
        foreach (var builtIn in TableArea.BuiltIn)
        {
            if (!areas.Contains(builtIn, StringComparer.Ordinal))
            {
                areas.Add(builtIn);
            }
        }

        AreaList.ItemsSource = areas.Select(a => new AreaOption(a)).ToArray();
        NewAreaBox.ItemsSource = areas;

        var keep = areas.Contains(_currentArea, StringComparer.Ordinal) ? _currentArea : areas[0];
        AreaList.SelectedItem = ((IEnumerable<AreaOption>)AreaList.ItemsSource).First(a => a.Area == keep);

        if (string.IsNullOrWhiteSpace(NewAreaBox.Text))
        {
            NewAreaBox.Text = keep;
        }
    }

    private void OnAreaChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AreaList.SelectedItem is AreaOption option)
        {
            _currentArea = option.Area;
            NewAreaBox.Text = option.Area;
            ReloadTables();
        }
    }

    private void ReloadTables()
    {
        _rows.Clear();

        var pending = _pendingCountByTable();

        foreach (var table in _tables.InArea(_currentArea))
        {
            _rows.Add(new TableRow(
                table.Id,
                table.Name,
                table.IsEnabled ? "启用" : "已停用",
                pending.TryGetValue(table.Name, out var count) && count > 0 ? $"{count} 张未结账单" : "空闲",
                table));
        }

        AreaTitle.Text = $"{_currentArea}（{_rows.Count} 桌）";
        NewNameBox.Text = _tables.SuggestName(_currentArea);
        UpdateSelectedText();
    }

    private Dictionary<string, int> _pendingCountByTable()
    {
        // 用未结账单推导占用，与桌台图同一口径
        var result = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var group in _tables.Map())
        {
            foreach (var slot in group.Slots.Where(s => s.IsOccupied))
            {
                result[slot.Table.Name] = result.GetValueOrDefault(slot.Table.Name) + 1;
            }
        }

        return result;
    }

    /// <summary>重新读一遍 app-config.json（记事本改完保存后用，不用重启程序）</summary>
    private void OnReloadFromFile(object sender, RoutedEventArgs e)
    {
        try
        {
            _tables.Reload();

            // 文件里可能整个区域都没了，选中项要重新对齐
            Reload();
            ReloadTables();

            ShowMessage("已重新读取配置文件", isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        try
        {
            var area = string.IsNullOrWhiteSpace(NewAreaBox.Text) ? TableArea.Hall : NewAreaBox.Text.Trim();
            var table = _tables.Add(NewNameBox.Text, area);

            _currentArea = area;
            Reload();
            ReloadTables();
            SelectTable(table.Id);

            ShowMessage($"已新增「{table.Name}」（{table.Area}）", isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (TableGrid.SelectedItem is not TableRow row)
        {
            ShowMessage("请先在列表里选一张桌", isError: true);
            return;
        }

        if (MessageBox.Show(
                $"确定删除「{row.Name}」？\n\n已结账的历史单据仍会保留这个桌名。",
                "删除桌台",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            _tables.Remove(row.Id);
            ReloadTables();
            ShowMessage($"已删除「{row.Name}」", isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void OnToggleEnabled(object sender, RoutedEventArgs e)
    {
        if (TableGrid.SelectedItem is not TableRow row)
        {
            ShowMessage("请先在列表里选一张桌", isError: true);
            return;
        }

        try
        {
            _tables.SetEnabled(row.Id, !row.Table.IsEnabled);
            ReloadTables();
            SelectTable(row.Id);
            ShowMessage($"「{row.Name}」已{(row.Table.IsEnabled ? "停用" : "启用")}", isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void SelectTable(long tableId)
    {
        var row = _rows.FirstOrDefault(r => r.Id == tableId);
        if (row is not null)
        {
            TableGrid.SelectedItem = row;
        }
    }

    /// <summary>
    /// 选中行变了就刷新"对选中的桌台：xxx"，并按是否有选中决定按钮可用性。
    /// </summary>
    /// <remarks>
    /// 这个事件原来没接：`SelectedText` 只在整页重载时更新，于是点一行桌台后
    /// 右侧仍写着"（未选中）"—— 人会以为没选上、再点一下，第二下正好落在「删除」上。
    /// </remarks>
    private void OnTableSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedText();

        var has = TableGrid.SelectedItem is TableRow;

        DeleteButton.IsEnabled = has;
        ToggleButton.IsEnabled = has;
    }

    private void UpdateSelectedText() =>
        SelectedText.Text = TableGrid.SelectedItem is TableRow row
            ? $"{row.Name}（{row.StatusText}）"
            : "（未选中）";

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    /// <summary>区域下拉项</summary>
    public sealed record AreaOption(string Area)
    {
        public string Display => Area;
    }

    /// <summary>桌台列表一行</summary>
    public sealed record TableRow(long Id, string Name, string StatusText, string OccupiedText, DiningTable Table);
}
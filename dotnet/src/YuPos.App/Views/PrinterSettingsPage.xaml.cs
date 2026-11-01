using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Printing;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.App.Views;

/// <summary>
/// 打印机设置。
///
/// <para>
/// 三栏：左已登记的打印机、中表单、右"分类 → 出品口"绑定。
/// 「测试打印」是最重要的一步 —— 装机时的纸宽、编码、选错机器
/// 都是"纸出来了才知道"，先打一张比什么都快。
/// </para>
/// </summary>
public partial class PrinterSettingsPage : UserControl
{
    private readonly AppServices _services;
    private readonly PrinterSettingsService _printers;
    private readonly ObservableCollection<PrinterRow> _rows = [];
    private readonly ObservableCollection<BindingRow> _bindings = [];

    private long? _editingId;
    private long? _currentCategoryId;

    public PrinterSettingsPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _printers = new PrinterSettingsService(services.Repositories);

        InitializeComponent();

        PrinterGrid.ItemsSource = _rows;
        BindingList.ItemsSource = _bindings;
        PaperBox.ItemsSource = new[] { "32 列（58mm）", "48 列（80mm）" };
        CutBox.ItemsSource = new[] { "全切", "半切" };

        Reload();
    }

    /// <summary>重新加载（从设置页外部调用也安全）</summary>
    public void Reload()
    {
        _rows.Clear();
        foreach (var printer in _printers.All())
        {
            _rows.Add(new PrinterRow(
                printer.Id,
                printer.IsEnabled ? printer.Name : $"{printer.Name}（已停用）",
                printer.Usage == PrinterUsage.Receipt ? "小票机" : "厨房机",
                $"{(printer.PaperCols == 48 ? "80mm" : "58mm")}",
                printer.IsDefault ? "默认" : string.Empty,
                printer));
        }

        ReloadInstalled();

        var categories = _services.Repositories.Categories.All()
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)
            .ToArray();

        var keep = _currentCategoryId;
        CategoryBox.ItemsSource = categories.Select(c => new CategoryOption(c.Id, c.Name)).ToArray();

        if (CategoryBox.Items.Count > 0)
        {
            var index = keep is { } id
                ? Array.FindIndex(categories, c => c.Id == id)
                : 0;

            CategoryBox.SelectedIndex = index >= 0 ? index : 0;
        }

        ReloadBindings();
    }

    private void ReloadInstalled()
    {
        var installed = PrinterSettingsService.InstalledPrinters();

        NameBox.ItemsSource = installed;
        InstalledHint.Text = installed.Count == 0
            ? "没读到本机打印机列表 —— 可以手动输入打印机名。"
            : $"本机已安装 {installed.Count} 台，可从下拉里选。";
    }

    private void ReloadBindings()
    {
        _bindings.Clear();

        if (_currentCategoryId is not { } categoryId)
        {
            return;
        }

        var bound = _printers.PrintersOf(categoryId).Select(p => p.Id).ToHashSet();

        foreach (var printer in _printers.ByUsage(PrinterUsage.Kitchen))
        {
            _bindings.Add(new BindingRow(
                printer.Id,
                $"{printer.Name}（{printer.PaperCols} 列）",
                bound.Contains(printer.Id)));
        }
    }

    private void OnPrinterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PrinterGrid.SelectedItem is not PrinterRow row)
        {
            return;
        }

        _editingId = row.Id;
        FormTitle.Text = $"修改：{row.Printer.Name}";

        NameBox.Text = row.Printer.Name;
        ReceiptRadio.IsChecked = row.Printer.Usage == PrinterUsage.Receipt;
        KitchenRadio.IsChecked = row.Printer.Usage == PrinterUsage.Kitchen;
        PaperBox.SelectedIndex = row.Printer.PaperCols == 48 ? 1 : 0;
        CutBox.SelectedIndex = row.Printer.CutMode == 1 ? 1 : 0;
        DefaultCheck.IsChecked = row.Printer.IsDefault;
        RemarkBox.Text = row.Printer.Remark ?? string.Empty;

        HideMessage();
    }

    private void OnNewPrinter(object sender, RoutedEventArgs e)
    {
        _editingId = null;
        FormTitle.Text = "新增打印机";
        NameBox.Text = string.Empty;
        ReceiptRadio.IsChecked = true;
        KitchenRadio.IsChecked = false;
        PaperBox.SelectedIndex = 0;
        CutBox.SelectedIndex = 0;
        DefaultCheck.IsChecked = false;
        RemarkBox.Text = string.Empty;
        HideMessage();
        NameBox.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Run(() =>
        {
            var usage = KitchenRadio.IsChecked == true ? PrinterUsage.Kitchen : PrinterUsage.Receipt;

            // 选厨房机但纸宽还停在 58mm，多半是忘了改 —— 直接按用途给合理默认
            var paperCols = PaperBox.SelectedIndex == 1 ? 48 : 32;
            var cutMode = CutBox.SelectedIndex == 1 ? 1 : 0;

            if (_editingId is { } id)
            {
                _printers.Update(id, NameBox.Text, usage, paperCols, cutMode, RemarkBox.Text);

                if (DefaultCheck.IsChecked == true)
                {
                    _printers.SetDefault(id);
                }

                Reload();
                ShowMessage($"已保存「{NameBox.Text.Trim()}」", isError: false);
                return;
            }

            var printer = _printers.Add(
                NameBox.Text,
                usage,
                paperCols,
                cutMode,
                DefaultCheck.IsChecked == true,
                RemarkBox.Text);

            Reload();
            _editingId = printer.Id;
            FormTitle.Text = $"修改：{printer.Name}";
            ShowMessage(
                $"已登记「{printer.Name}」。建议点「测试打印」确认纸宽与中文都正常。",
                isError: false);
        });
    }

    private void OnSetDefault(object sender, RoutedEventArgs e)
    {
        if (PrinterGrid.SelectedItem is not PrinterRow row)
        {
            ShowMessage("请先选一台打印机", isError: true);
            return;
        }

        Run(() =>
        {
            _printers.SetDefault(row.Id);
            Reload();
            ShowMessage($"「{row.Printer.Name}」已设为默认{row.UsageText}", isError: false);
        });
    }

    private void OnTogglePrinter(object sender, RoutedEventArgs e)
    {
        if (PrinterGrid.SelectedItem is not PrinterRow row)
        {
            ShowMessage("请先选一台打印机", isError: true);
            return;
        }

        Run(() =>
        {
            _printers.SetEnabled(row.Id, !row.Printer.IsEnabled);
            Reload();
            ShowMessage($"「{row.Printer.Name}」已{(row.Printer.IsEnabled ? "停用" : "启用")}", isError: false);
        });
    }

    private void OnDeletePrinter(object sender, RoutedEventArgs e)
    {
        if (PrinterGrid.SelectedItem is not PrinterRow row)
        {
            ShowMessage("请先选一台打印机", isError: true);
            return;
        }

        if (MessageBox.Show(
                $"确定删除「{row.Printer.Name}」？\n\n它的「分类 → 出品口」绑定会一并清掉；历史打印记录不受影响。",
                "删除打印机",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            _printers.Delete(row.Id);
            Reload();
            ShowMessage($"已删除「{row.Printer.Name}」", isError: false);
        });
    }

    /// <summary>
    /// 测试打印。
    /// </summary>
    /// <remarks>
    /// 一定要让人看到"打到哪台机器上"：测试页纸上印了打印机名，
    /// 万一选错机器（比如把厨房单打到小票机），纸上会自己说明。
    /// </remarks>
    private void OnTestPrint(object sender, RoutedEventArgs e)
    {
        if (PrinterGrid.SelectedItem is not PrinterRow row)
        {
            ShowMessage("请先选一台打印机", isError: true);
            return;
        }

        Run(() =>
        {
            var result = _printers.PrintTestPage(row.Id, _services.Printer);

            ShowMessage(
                result.Printed
                    ? $"已向「{row.Printer.Name}」发出测试页{(result.Simulated ? "（模拟模式：写到了诊断目录）" : string.Empty)}"
                    : $"测试打印失败：{result.Message}",
                isError: !result.Printed);
        });
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        _currentCategoryId = (CategoryBox.SelectedItem as CategoryOption)?.Id;
        ReloadBindings();
    }

    private void OnBindingToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: BindingRow row } box || _currentCategoryId is not { } categoryId)
        {
            return;
        }

        // IsChecked 走的是 OneWay 绑定（由数据决定），所以这里以"取反"为准
        var shouldBind = box.IsChecked == true;
        Run(() =>
        {
            _printers.Bind(categoryId, row.PrinterId, shouldBind);
            ReloadBindings();
            ShowMessage(
                shouldBind
                    ? $"「{CategoryBox.Text}」的菜会送「{row.Display}」"
                    : $"「{CategoryBox.Text}」不再送「{row.Display}」",
                isError: false);
        });
    }

    // ─────────────────────── 辅助 ───────────────────────

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message, isError: true);
        }
    }

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessageText.Visibility = Visibility.Collapsed;

    /// <summary>打印机列表一行</summary>
    public sealed record PrinterRow(
        long Id,
        string Name,
        string UsageText,
        string PaperText,
        string DefaultText,
        Printer Printer);

    /// <summary>分类下拉项</summary>
    public sealed record CategoryOption(long Id, string Name);

    /// <summary>分类绑定的一行</summary>
    public sealed record BindingRow(long PrinterId, string Display, bool IsBound);
}
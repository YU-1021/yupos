using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
// 弹窗统一走 HandyControl（与其余界面同一套外观与按钮顺序）
using MessageBox = HandyControl.Controls.MessageBox;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Menu;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.App.Views;

/// <summary>
/// 菜单管理：分类与菜品的维护。
///
/// <para>
/// 三栏：左分类、中菜品、右编辑表单。
/// 表单是"选中即填充、改完点保存"的模式 —— 不做弹窗，
/// 因为改菜单常常要连着改好几道菜，弹窗会一路挡着看不了列表。
/// </para>
/// </summary>
public partial class MenuAdminPage : UserControl
{
    private readonly MenuService _menu;
    private readonly ObservableCollection<CategoryRow> _categories = [];
    private readonly ObservableCollection<DishRow> _dishes = [];

    private long? _currentCategoryId;
    private long? _editingDishId;
    private string? _pendingDishName;

    public MenuAdminPage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _menu = services.MenuAdmin;

        InitializeComponent();

        CategoryList.ItemsSource = _categories;
        DishGrid.ItemsSource = _dishes;
        UnitBox.ItemsSource = new[] { "份", "斤", "瓶", "例", "只", "条", "碗", "位" };
        UnitBox.Text = "份";

        Reload();
    }

    /// <summary>新增菜品时预填的菜名（点菜页"临时菜"转正式菜用得上）</summary>
    public void PrefillNewDish(string dishName)
    {
        _editingDishId = null;
        _pendingDishName = dishName;
        FormTitle.Text = "新增菜品";
        NameBox.Text = dishName;
        PriceBox.Clear();
        UnitBox.Text = "份";
        CodeBox.Clear();
        KitchenCheck.IsChecked = true;
        NameBox.Focus();
    }

    // ─────────────────────── 加载 ───────────────────────

    private void Reload()
    {
        var keep = _currentCategoryId;

        // 菜单的真相在文件里：把路径摊在界面上，店主才知道该改哪个文件
        MenuFileText.Text = $"菜单文件：{_menu.FilePath}　（用记事本改完保存，点右边「重新读取文件」即可生效，不用重启）";

        _categories.Clear();
        foreach (var category in _menu.Categories(includeDisabled: true))
        {
            _categories.Add(new CategoryRow(
                category.Id,
                category.IsEnabled ? category.Name : $"{category.Name}（已停用）",
                category));
        }


        if (_categories.Count == 0)
        {
            _currentCategoryId = null;
            CategoryList.SelectedItem = null;
            ReloadDishes();
            return;
        }

        var index = keep is { } id ? _categories.ToList().FindIndex(c => c.Id == id) : 0;
        CategoryList.SelectedIndex = index >= 0 ? index : 0;
    }

    private void ReloadDishes()
    {
        _dishes.Clear();

        if (_currentCategoryId is not { } categoryId)
        {
            DishTitle.Text = "菜品";
            return;
        }

        var all = _menu.DishesIn(categoryId, includeDisabled: true);
        foreach (var dish in all)
        {
            _dishes.Add(new DishRow(
                dish.Id,
                dish.Name,
                Money.ToYuanText(dish.PriceCent),
                dish.Unit,
                dish.PrintKitchen ? "送" : "—",
                dish.IsEnabled ? "启用" : "已停用",
                dish));
        }

        DishTitle.Text = $"{(CategoryList.SelectedItem is CategoryRow row ? row.Display : string.Empty)}（{_dishes.Count} 道菜）";
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        _currentCategoryId = (CategoryList.SelectedItem as CategoryRow)?.Id;

        // **切分类必须放弃编辑中的菜品**：`ReloadDishes` 会清空表格选中，
        // 但 `_editingDishId` 原来不变 —— 于是"改完小炒肉价格没保存 → 切到酒水 →
        // 点保存"会改到上一个分类里那道看不见的菜，菜单价错了还很难发现。
        _editingDishId = null;
        ResetDishForm();

        ReloadDishes();
        HideMessage();
    }

    /// <summary>把右栏的表单清成"新增"状态</summary>
    private void ResetDishForm()
    {
        FormTitle.Text = "新增菜品";
        NameBox.Clear();
        PriceBox.Clear();
        UnitBox.Text = "份";
        CodeBox.Clear();
        KitchenCheck.IsChecked = true;
    }

    private void OnDishChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DishGrid.SelectedItem is not DishRow row)
        {
            return;
        }

        _editingDishId = row.Id;
        FormTitle.Text = $"编辑：{row.Name}";

        NameBox.Text = row.Dish.Name;
        PriceBox.Text = Money.ToYuanText(row.Dish.PriceCent);
        UnitBox.Text = row.Dish.Unit;
        CodeBox.Text = row.Dish.Code ?? string.Empty;
        KitchenCheck.IsChecked = row.Dish.PrintKitchen;

        HideMessage();
    }

    // ─────────────────────── 分类操作 ───────────────────────

    /// <summary>把整份菜单导出成一个文件（店主可以拿去备份、或改完再导回来）</summary>
    private void OnExportMenu(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出菜单",
            FileName = "menu.json",
            Filter = "菜单文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        Run(() =>
        {
            File.WriteAllText(dialog.FileName, _menu.ExportText(), new System.Text.UTF8Encoding(false));
            ShowMessage($"已导出到 {dialog.FileName}", isError: false);
        });
    }

    /// <summary>导入一份菜单（覆盖式：整份替换分类与菜品）</summary>
    private void OnImportMenu(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入菜单",
            Filter = "菜单文件 (*.json)|*.json|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (MessageBox.Show(
                $"会用「{Path.GetFileName(dialog.FileName)}」整份替换现有菜单（分类与菜品都会换掉，历史订单不受影响）。\n\n确定导入？",
                "导入菜单",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            _menu.Import(File.ReadAllText(dialog.FileName));

            _currentCategoryId = null;
            Reload();

            ShowMessage($"已导入 {Path.GetFileName(dialog.FileName)}", isError: false);
        });
    }

    /// <summary>重新读一遍 menu.json（有人在记事本里改完保存了，不用重启程序）</summary>
    private void OnReloadFromFile(object sender, RoutedEventArgs e) =>
        Run(() =>
        {
            _menu.Reload();

            // 文件里可能整个分类都没了，选中的那个已经不存在 —— 回到第一个
            _currentCategoryId = null;
            Reload();

            ShowMessage("已重新读取菜单文件", isError: false);
        });

    private void OnAddCategory(object sender, RoutedEventArgs e)
    {        var name = Ask("新增分类", "分类名：", string.Empty);
        if (name is null)
        {
            return;
        }

        Run(() =>
        {
            var category = _menu.AddCategory(name);
            _currentCategoryId = category.Id;
            Reload();
            ShowMessage($"已新增分类「{category.Name}」", isError: false);
        });
    }

    private void OnRenameCategory(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryRow row)
        {
            ShowMessage("请先选一个分类", isError: true);
            return;
        }

        var name = Ask("分类改名", "新的分类名：", row.Category.Name);
        if (name is null)
        {
            return;
        }

        Run(() =>
        {
            _menu.RenameCategory(row.Id, name);
            _currentCategoryId = row.Id;
            Reload();
            ShowMessage($"已改名为「{name}」", isError: false);
        });
    }

    private void OnToggleCategory(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryRow row)
        {
            ShowMessage("请先选一个分类", isError: true);
            return;
        }

        Run(() =>
        {
            _menu.SetCategoryEnabled(row.Id, !row.Category.IsEnabled);
            _currentCategoryId = row.Id;
            Reload();
            ShowMessage($"「{row.Category.Name}」已{(row.Category.IsEnabled ? "停用" : "启用")}", isError: false);
        });
    }

    private void OnDeleteCategory(object sender, RoutedEventArgs e)
    {
        if (CategoryList.SelectedItem is not CategoryRow row)
        {
            ShowMessage("请先选一个分类", isError: true);
            return;
        }

        if (MessageBox.Show(
                $"确定删除分类「{row.Category.Name}」？\n\n（分类下面还有菜时不允许删除）",
                "删除分类",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            _menu.DeleteCategory(row.Id);
            Reload();
            ShowMessage($"已删除分类「{row.Category.Name}」", isError: false);
        });
    }

    private void OnMoveCategoryUp(object sender, RoutedEventArgs e) => MoveCategory(-1);

    private void OnMoveCategoryDown(object sender, RoutedEventArgs e) => MoveCategory(1);

    private void MoveCategory(int delta)
    {
        if (CategoryList.SelectedItem is not CategoryRow row)
        {
            ShowMessage("请先选一个分类", isError: true);
            return;
        }

        Run(() =>
        {
            _menu.MoveCategory(row.Id, delta);
            _currentCategoryId = row.Id;
            Reload();
        });
    }

    // ─────────────────────── 菜品操作 ───────────────────────

    private void OnNewDish(object sender, RoutedEventArgs e)
    {
        _editingDishId = null;
        FormTitle.Text = "新增菜品";
        NameBox.Text = _pendingDishName ?? string.Empty;
        _pendingDishName = null;
        PriceBox.Clear();
        UnitBox.Text = "份";
        CodeBox.Clear();
        KitchenCheck.IsChecked = true;
        HideMessage();
        NameBox.Focus();
    }

    private void OnClearForm(object sender, RoutedEventArgs e) => OnNewDish(sender, e);

    private void OnSaveDish(object sender, RoutedEventArgs e)
    {
        // 新增菜品必须先有分类；编辑时分类无关（菜品已经在某个分类里了）
        if (_editingDishId is null && _currentCategoryId is null)
        {
            ShowMessage("请先在左栏选一个分类", isError: true);
            return;
        }

        Run(() =>
        {
            var priceText = PriceBox.Text;

            if (!MenuService.TryParseYuan(priceText, out var priceCent))
            {
                throw new DomainValidationException("售价请填合法的金额（如 28 或 28.50，最多两位小数）");
            }

            var unit = string.IsNullOrWhiteSpace(UnitBox.Text) ? "份" : UnitBox.Text;

            if (_editingDishId is { } dishId)
            {
                // 兜一层：表单里的菜必须属于当前分类。正常流程已经保证（切分类会重置），
                // 但"看不见的那道菜被改掉"这种错代价太大，值得再挡一次。
                if (!_dishes.Any(d => d.Id == dishId))
                {
                    throw new DomainValidationException(
                        "这张表单对应的是上一个分类里的菜，请重新在右栏选中要改的那道菜再保存");
                }

                _menu.UpdateDish(
                    dishId,
                    NameBox.Text,
                    priceCent,
                    unit,
                    KitchenCheck.IsChecked == true,
                    CodeBox.Text);

                ReloadDishes();
                ShowMessage($"已保存「{NameBox.Text.Trim()}」", isError: false);
                return;
            }

            var dish = _menu.AddDish(
                _currentCategoryId!.Value,
                NameBox.Text,
                priceCent,
                unit,
                KitchenCheck.IsChecked == true,
                CodeBox.Text);

            ReloadDishes();
            _editingDishId = dish.Id;
            FormTitle.Text = $"编辑：{dish.Name}";
            ShowMessage($"已新增菜品「{dish.Name}」", isError: false);
        });
    }

    private void OnToggleDish(object sender, RoutedEventArgs e)
    {
        if (DishGrid.SelectedItem is not DishRow row)
        {
            ShowMessage("请先选一道菜", isError: true);
            return;
        }

        Run(() =>
        {
            _menu.SetDishEnabled(row.Id, !row.Dish.IsEnabled);
            ReloadDishes();
            ShowMessage($"「{row.Name}」已{(row.Dish.IsEnabled ? "停用" : "启用")}", isError: false);
        });
    }

    private void OnDeleteDish(object sender, RoutedEventArgs e)
    {
        if (DishGrid.SelectedItem is not DishRow row)
        {
            ShowMessage("请先选一道菜", isError: true);
            return;
        }

        if (MessageBox.Show(
                $"确定删除「{row.Name}」？\n\n（卖出过的菜不允许删除，只能停用）",
                "删除菜品",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        Run(() =>
        {
            _menu.DeleteDish(row.Id);
            ReloadDishes();
            ShowMessage($"已删除「{row.Name}」", isError: false);
        });
    }

    private void OnMoveDishUp(object sender, RoutedEventArgs e) => MoveDish(-1);

    private void OnMoveDishDown(object sender, RoutedEventArgs e) => MoveDish(1);

    private void MoveDish(int delta)
    {
        if (DishGrid.SelectedItem is not DishRow row)
        {
            ShowMessage("请先选一道菜", isError: true);
            return;
        }

        Run(() =>
        {
            _menu.MoveDish(row.Id, delta);
            ReloadDishes();
        });
    }

    private void OnMoveDishToCategory(object sender, RoutedEventArgs e)
    {
        if (DishGrid.SelectedItem is not DishRow row)
        {
            ShowMessage("请先选一道菜", isError: true);
            return;
        }

        var options = _menu.Categories(includeDisabled: true).Where(c => c.Id != _currentCategoryId).ToArray();
        if (options.Length == 0)
        {
            ShowMessage("只有一个分类，没有可移动的目标", isError: true);
            return;
        }

        var pick = AskChoice(
            "改分类",
            $"把「{row.Name}」移到哪个分类？",
            [.. options.Select(c => (c.Id, c.Name))]);

        if (pick is not { } targetCategoryId)
        {
            return;
        }

        Run(() =>
        {
            _menu.MoveDishToCategory(row.Id, targetCategoryId);
            ReloadDishes();
            ShowMessage($"「{row.Name}」已改到「{options.First(c => c.Id == targetCategoryId).Name}」", isError: false);
        });
    }

    // ─────────────────────── 辅助 ───────────────────────

    /// <summary>统一的动作包装：业务异常与文件 IO 异常都显示给人看，界面不崩</summary>
    /// <remarks>
    /// <b>只接 DomainException 是不够的</b>：导出到被 Excel/记事本占用的文件、
    /// U 盘被拔、磁盘满，抛的是 <c>IOException</c> / <c>UnauthorizedAccessException</c>。
    /// 它们会穿到全局兜底 → 弹"刚才有一次操作出错了"并**整页重建**，
    /// 正在编辑的菜单表单（刚改好的价格）随页面一起丢掉。
    /// </remarks>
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage($"文件操作失败：{ex.Message}（文件被别的程序占用？先关掉 Excel/记事本再试）", isError: true);
        }
    }

    private void ShowMessage(string message, bool isError)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessageText.Visibility = Visibility.Collapsed;

    /// <summary>问一句文本（分类名之类）。取消返回 null。</summary>
    private string? Ask(string title, string label, string initial)
    {
        var dialog = new TextInputDialog(title, label, initial) { Owner = Window.GetWindow(this) };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    /// <summary>从若干选项里挑一个。取消返回 null。</summary>
    private long? AskChoice(string title, string label, IReadOnlyList<(long Id, string Name)> options)
    {
        var dialog = new ChoiceDialog(title, label, [.. options.Select(o => (o.Id, o.Name))])
        {
            Owner = Window.GetWindow(this)
        };

        return dialog.ShowDialog() == true ? dialog.SelectedId : null;
    }

    /// <summary>分类列表的一行（Display 带「已停用」后缀，便于一眼看出状态）</summary>
    public sealed record CategoryRow(long Id, string Display, Category Category);

    /// <summary>菜品列表的一行</summary>
    public sealed record DishRow(
        long Id,
        string Name,
        string PriceText,
        string Unit,
        string KitchenText,
        string StatusText,
        Dish Dish);
}
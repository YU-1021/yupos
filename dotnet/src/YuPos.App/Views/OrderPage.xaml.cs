using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using YuPos.App.Services;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.App.Views;

/// <summary>
/// 点单页：选桌 → 点菜 → 组成购物车 → 开单。
///
/// <para>
/// 布局与旧版一致：左「菜单浏览」（分类 + 菜品）、右「购物车」（桌号 + 明细 + 合计）。
/// 界面检查要求「菜单浏览区 + 购物车区 + 桌号预设不少于 12 个」，
/// 三者在这一页都有对应区域。
/// </para>
///
/// <para>
/// 所有规则（同菜合并、临时菜品置顶、停售拦截、金额计算）都在
/// <see cref="DraftCart"/> 里，本页只做展示与转发 ——
/// 换前端（平板、扫码点餐）时那些规则不用重写。
/// </para>
/// </summary>
public partial class OrderPage : UserControl
{
    /// <summary>桌号预设：1~12 号桌（与旧版一致，界面检查也要求至少 12 个）</summary>
    private static readonly IReadOnlyList<string> TablePresetValues =
        Enumerable.Range(1, 12).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    private readonly AppServices _services;
    private readonly DraftCart _cart = new();
    private readonly ObservableCollection<CartRow> _rows = [];
    private readonly ObservableCollection<CategoryView> _categories = [];
    private readonly ObservableCollection<DishView> _dishes = [];

    private long? _selectedCategoryId;

    public OrderPage(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();
        DataContext = this;

        CategoryList.ItemsSource = _categories;
        DishList.ItemsSource = _dishes;
        CartList.ItemsSource = _rows;

        LoadMenu();
        RefreshCart();
    }

    /// <summary>菜品分类（左侧列表）</summary>
    public ObservableCollection<CategoryView> Categories => _categories;

    /// <summary>当前分类下的菜品（中间按钮区）</summary>
    public ObservableCollection<DishView> Dishes => _dishes;

    /// <summary>购物车明细</summary>
    public ObservableCollection<CartRow> CartRows => _rows;

    /// <summary>桌号预设（绑定到工具条）</summary>
    public IReadOnlyList<string> TablePresets => TablePresetValues;

    public string TotalText => Money.ToYuanWithSymbol(_cart.TotalCent);

    public string TotalQtyText => $"{_cart.TotalQty} 件";

    public string TableText => _cart.TableNo is null ? "打包带走" : $"{_cart.TableNo} 号桌";

    public string CartEmptyVisibility => _cart.IsEmpty ? "Visible" : "Collapsed";

    // ─────────────────────── 菜单 ───────────────────────

    private void LoadMenu()
    {
        _categories.Clear();

        var categories = _services.Repositories.Categories.All()
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)
            .ToArray();

        foreach (var category in categories)
        {
            _categories.Add(new CategoryView(category.Id, category.Name));
        }

        if (_categories.Count > 0)
        {
            CategoryList.SelectedIndex = 0;
            _selectedCategoryId = _categories[0].Id;
            LoadDishes(_selectedCategoryId.Value);
        }
    }

    private void LoadDishes(long categoryId)
    {
        _dishes.Clear();

        var dishes = _services.Repositories.Dishes.All()
            .Where(d => d.CategoryId == categoryId && d.IsEnabled)
            .OrderBy(d => d.SortNo)
            .ThenBy(d => d.Id)
            .ToArray();

        foreach (var dish in dishes)
        {
            _dishes.Add(new DishView(
                dish.Id,
                dish.Name,
                Money.ToYuanWithSymbol(dish.PriceCent),
                dish.PrintKitchen,
                dish));
        }
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is CategoryView category)
        {
            _selectedCategoryId = category.Id;
            LoadDishes(category.Id);
        }
    }

    // ─────────────────────── 点菜 ───────────────────────

    private void OnDishClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DishView view })
        {
            return;
        }

        var categoryName = _categories.FirstOrDefault(c => c.Id == _selectedCategoryId)?.Name;

        try
        {
            _cart.AddDish(view.Dish, qty: 1, categoryName: categoryName);
            RefreshCart();
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void OnTableClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tableNo })
        {
            return;
        }

        _cart.SetTable(tableNo);
        RefreshCart();
    }

    private void OnPackClick(object sender, RoutedEventArgs e)
    {
        _cart.SetTable(null);
        RefreshCart();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _cart.ClearLinesOnly();
        RefreshCart();
    }

    private void OnAddCustomClick(object sender, RoutedEventArgs e)
    {
        // 临时菜品要输名称与价格。界面规约禁止用系统输入框（无法统一外观、
        // 也不会走我们的校验），所以这里用内嵌的输入区。
        CustomArea.Visibility = Visibility.Visible;
        CustomName.Focus();
    }

    private void OnCustomCancel(object sender, RoutedEventArgs e)
    {
        CustomArea.Visibility = Visibility.Collapsed;
        CustomName.Clear();
        CustomPrice.Clear();
    }

    private void OnCustomConfirm(object sender, RoutedEventArgs e)
    {
        try
        {
            var yuan = decimal.TryParse(
                CustomPrice.Text,
                System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed)
                ? parsed
                : 0m;

            _cart.AddCustomDish(CustomName.Text, Money.FromYuan(yuan));
            OnCustomCancel(sender, e);
            RefreshCart();
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void OnQtyMinus(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartRow row })
        {
            _cart.ChangeQty(row.LineId, row.Qty - 1);
            RefreshCart();
        }
    }

    private void OnQtyPlus(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartRow row })
        {
            _cart.ChangeQty(row.LineId, row.Qty + 1);
            RefreshCart();
        }
    }

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartRow row })
        {
            _cart.Remove(row.LineId);
            RefreshCart();
        }
    }

    // ─────────────────────── 开单 ───────────────────────

    private void OnSaveOrder(object sender, RoutedEventArgs e)
    {
        try
        {
            var order = _services.Orders.CreateOrder(
                _cart,
                _services.Session.RequireOperatorId(),
                _services.Settings.App.OrderNoPrefix);

            _cart.ClearLinesOnly();
            RefreshCart();

            ShowMessage($"已开单 {order.OrderNo}（{order.TableNo ?? "打包"}），合计 {Money.ToYuanWithSymbol(order.TotalCent)}", isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    // ─────────────────────── 刷新 ───────────────────────

    private void RefreshCart()
    {
        _rows.Clear();

        foreach (var line in _cart.Lines)
        {
            _rows.Add(new CartRow(
                line.LineId,
                line.DishName,
                line.Qty,
                Money.ToYuanText(line.AmountCent),
                line.Remark,
                line.IsCustom ? "临时" : string.Empty,
                line));
        }

        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(TotalQtyText));
        OnPropertyChanged(nameof(TableText));
        OnPropertyChanged(nameof(CartEmptyVisibility));
    }

    private void ShowMessage(string message, bool isError = true)
    {
        MessageText.Text = message;
        MessageNote.Style = (Style)FindResource(isError ? "Note.Err" : "Note.Ok");
        MessageText.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "Brush.Danger" : "Brush.Success");
        MessageNote.Visibility = Visibility.Visible;
    }

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>左侧分类项</summary>
    public sealed record CategoryView(long Id, string Name);

    /// <summary>菜品按钮项</summary>
    public sealed record DishView(long Id, string Name, string PriceText, bool PrintKitchen, Dish Dish);

    /// <summary>购物车行</summary>
    public sealed record CartRow(
        long LineId,
        string DishName,
        long Qty,
        string AmountText,
        string? Remark,
        string TagText,
        CartLine Line);
}

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Navigation;
using YuPos.App.Services;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.App.Views;

/// <summary>
/// 点单页：选桌 → 点菜 → 组成购物车 → 开单。
///
/// <para>
/// 所有规则（同菜合并、临时菜品置顶、停售拦截、金额计算）都在
/// <see cref="DraftCart"/> 里，本页只做展示与转发 ——
/// 换前端（平板、扫码点餐）时那些规则不用重写。
/// </para>
///
/// <para>
/// 界面用原生控件 + 具名元素直接赋值，不用数据绑定：
/// 这些值只在"加菜/改数量/清空"时更新，直接赋值比绑定少一层
/// "改了属性忘了通知"的风险，也更好排查。
/// </para>
/// </summary>
public partial class OrderPage : UserControl
{
    /// <summary>桌号预设：1~12 号桌（与旧版一致）</summary>
    private static readonly string[] TablePresetValues =
        [.. Enumerable.Range(1, 12).Select(i => i.ToString(CultureInfo.InvariantCulture))];

    private readonly AppServices _services;
    private readonly DraftCart _cart = new();
    private readonly ObservableCollection<CartRow> _rows = [];
    private readonly ObservableCollection<CategoryView> _categories = [];
    private readonly ObservableCollection<DishView> _dishes = [];

    private readonly OrderSession _session;
    private readonly ObservableCollection<ExistingRow> _existing = [];

    /// <summary>当前会话对应的订单 id：新开台在"开单"之后才有，加菜模式进来就有</summary>
    private long? _orderId;

    private long? _selectedCategoryId;

    public OrderPage(AppServices services, OrderSession session)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _session = session ?? OrderSession.Takeaway();

        InitializeComponent();

        TableItems.ItemsSource = TablePresetValues;
        CategoryList.ItemsSource = _categories;
        DishList.ItemsSource = _dishes;
        CartList.ItemsSource = _rows;
        ExistingList.ItemsSource = _existing;

        LoadMenu();
        LoadSession();
        RefreshCart();
    }

    // ─────────────────────── 会话（开台 / 加菜） ───────────────────────

    /// <summary>
    /// 按会话准备页面：新开台带桌名与人数；加菜带已有订单。
    /// </summary>
    /// <remarks>
    /// 加菜模式把已点的菜列出来（只读）：客人问"我们点了什么"时能直接看，
    /// 也避免重复点同一道。**不提供删菜** —— 退菜统一在收银页做，
    /// 那里才有完整的账目上下文与操作留痕。
    /// </remarks>
    private void LoadSession()
    {
        if (_session.IsAddMode)
        {
            _orderId = _session.OrderId;

            var detail = _services.Orders.GetDetail(_orderId!.Value);
            if (detail is null)
            {
                ShowMessage("这张单已不存在，请回主页刷新", isError: true);
                return;
            }

            _cart.SetTable(detail.Order.TableNo);
            _cart.SetPeopleCount(detail.Order.PeopleCount);

            _existing.Clear();
            foreach (var line in detail.Lines.Effective.Where(l => l.EffectiveQty > 0))
            {
                _existing.Add(new ExistingRow(line.DishName, line.EffectiveQty));
            }

            ExistingArea.Visibility = _existing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ExistingArea.Header = $"已点菜品（{_existing.Count} 项）";

            SaveButton.Content = "加菜";
            SessionText.Text = $"{TableNumber.Display(detail.Order.TableNo)}　{detail.Order.OrderNo}　加菜";
            SendKitchenButton.IsEnabled = true;
            PackButton.Visibility = Visibility.Collapsed;

            return;
        }

        // 新开台：桌名与人数由主页带过来
        _cart.SetTable(_session.TableName);
        _cart.SetPeopleCount(_session.PeopleCount);

        SaveButton.Content = "开单";
        SessionText.Text = _session.TableName is { Length: > 0 } table
            ? $"{TableNumber.Display(table)}　{_session.PeopleCount} 人　待开台"
            : $"打包带走　{_session.PeopleCount} 人　待开单";
    }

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
            _dishes.Add(new DishView(dish.Id, dish.Name, Money.ToYuanWithSymbol(dish.PriceCent), dish));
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
        if (sender is Button { Tag: string tableNo })
        {
            _cart.SetTable(tableNo);
            RefreshCart();
        }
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
        // 临时菜品要输名称与价格。界面规约禁止用系统输入框
        //（无法统一外观、也不走我们的校验），所以用内嵌输入区。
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
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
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
            var operatorId = _services.Session.RequireOperatorId();

            if (_session.IsAddMode)
            {
                // 加菜：往已有单上追加 ADD 行，不改动原行
                var updated = _services.Orders.AddDishes(_orderId!.Value, _cart, operatorId);
                _cart.ClearLinesOnly();
                RefreshCart();

                // 加完刷新"已点菜品"，让收银员看到确实加上去了
                LoadExistingOnly();

                ShowMessage($"已加菜，当前合计 {Money.ToYuanWithSymbol(updated.TotalCent)}（记得出单到厨房）", isError: false);
                return;
            }

            var order = _services.Orders.CreateOrder(
                _cart,
                operatorId,
                _services.Settings.App.OrderNoPrefix);

            _orderId = order.Id;
            _cart.ClearLinesOnly();
            RefreshCart();

            // 开完单才能出单到厨房
            SendKitchenButton.IsEnabled = true;
            SaveButton.Content = "继续加菜";

            ShowMessage(
                $"已开单 {order.OrderNo}（{TableNumber.Display(order.TableNo)}），" +
                $"合计 {Money.ToYuanWithSymbol(order.TotalCent)}（记得出单到厨房）",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    /// <summary>重新读一遍已有明细（加菜后用）</summary>
    private void LoadExistingOnly()
    {
        if (_orderId is not { } id)
        {
            return;
        }

        var detail = _services.Orders.GetDetail(id);
        if (detail is null)
        {
            return;
        }

        _existing.Clear();
        foreach (var line in detail.Lines.Effective.Where(l => l.EffectiveQty > 0))
        {
            _existing.Add(new ExistingRow(line.DishName, line.EffectiveQty));
        }

        ExistingArea.Visibility = _existing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExistingArea.Header = $"已点菜品（{_existing.Count} 项）";
    }

    /// <summary>
    /// 出单到厨房。
    /// </summary>
    /// <remarks>
    /// 刻意做成**手动**：点完菜先让收银员核对一遍再送厨房，
    /// 点错了还能改；自动出单会把错误也一起送到厨房。
    /// </remarks>
    private void OnSendKitchen(object sender, RoutedEventArgs e)
    {
        if (_orderId is not { } id)
        {
            ShowMessage("还没有单，先点「开单」", isError: true);
            return;
        }

        try
        {
            var outcome = _services.Printing.SendKitchen(id, _services.Session.RequireOperatorId());
            ShowMessage(outcome.Message, isError: !outcome.Dispatched);
        }
        catch (DomainException ex)
        {
            ShowMessage($"出单失败：{ex.Message}", isError: true);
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
                line));
        }

        TotalText.Text = Money.ToYuanWithSymbol(_cart.TotalCent);
        TotalQtyText.Text = $"{_cart.TotalQty} 件　{TableText()}";
        CartEmptyText.Visibility = _cart.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private string TableText() =>
        _cart.TableNo is null ? "打包带走" : $"{_cart.TableNo} 号桌";

    private void ShowMessage(string message, bool isError = true)
    {
        MessageText.Text = message;
        MessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        MessageText.Visibility = Visibility.Visible;
    }

    /// <summary>左侧分类项</summary>
    public sealed record CategoryView(long Id, string Name);

    /// <summary>菜品按钮项</summary>
    public sealed record DishView(long Id, string Name, string PriceText, Dish Dish);

    /// <summary>已点菜品的一行（加菜模式只读展示）</summary>
    public sealed record ExistingRow(string DishName, long Qty);

    /// <summary>购物车行</summary>
    public sealed record CartRow(
        long LineId,
        string DishName,
        long Qty,
        string AmountText,
        string? Remark,
        CartLine Line);
}

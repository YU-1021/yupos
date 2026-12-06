using System.Collections.ObjectModel;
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
            AttachToOrder(_session.OrderId!.Value, "加菜模式：点菜后按「加菜」追加到这张单");
            return;
        }

        // 新开台：桌名与人数由主页带过来。此时还没有订单，
        // 点完菜按「开单」才落库；落库后**同一个页面自动变成加菜模式**。
        _cart.SetTable(_session.TableName);
        _cart.SetPeopleCount(_session.PeopleCount);

        SaveButton.Content = "开单";

        // 人数为 0 表示开台时选了「不限」，这时不显示人数 ——
        // 挂一个"0 人"在桌名后面比不写更让人犯嘀咕
        var people = _session.PeopleCount > 0
            ? $"　{_session.PeopleCount} 人"
            : string.Empty;

        SessionText.Text = _session.TableName is { Length: > 0 } table
            ? $"{TableNumber.Display(table)}{people}"
            : $"打包带走{people}";
        SessionHintText.Text = "点完菜后按「开单」";
        RefreshKitchenButton();
    }

    /// <summary>
    /// 把页面挂到一张已存在的订单上（进入加菜模式）。
    /// </summary>
    /// <remarks>
    /// 新开台「开单」之后也走这里 —— 这是关键：
    /// 开完单留在同一个页面继续加菜，而不是清空购物车、
    /// 让人以为没成功、也不知道去哪儿加菜。
    /// </remarks>
    private void AttachToOrder(long orderId, string hint)
    {
        var detail = _services.Orders.GetDetail(orderId);
        if (detail is null)
        {
            ShowMessage("这张单已不存在，请回主页刷新", isError: true);
            return;
        }

        _orderId = orderId;
        _cart.SetTable(detail.Order.TableNo);
        _cart.SetPeopleCount(detail.Order.PeopleCount);

        LoadExisting();

        SaveButton.Content = "加菜";
        SessionText.Text = $"{TableNumber.Display(detail.Order.TableNo)}　{detail.Order.OrderNo}";
        SessionHintText.Text = hint;
        RefreshKitchenButton();
    }

    /// <summary>重新读一遍「已点菜品」（开单与加菜后都要刷）</summary>
    private void LoadExisting()
    {
        _existing.Clear();

        var detail = _orderId is { } id ? _services.Orders.GetDetail(id) : null;
        if (detail is null)
        {
            ExistingArea.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var line in detail.Lines.Effective.Where(l => l.EffectiveQty > 0))
        {
            _existing.Add(new ExistingRow(
                line.DishName,
                $"{line.EffectiveQty}{line.Unit}",
                string.IsNullOrWhiteSpace(line.Remark) ? string.Empty : $"备注：{line.Remark}",
                line.PrintKitchen ? string.Empty : "不上厨房"));
        }

        ExistingArea.Visibility = _existing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExistingArea.Header = $"已点菜品（{_existing.Count} 项，退菜请到收银页）";
    }

    // ─────────────────────── 菜单 ───────────────────────

    private void LoadMenu()
    {
        _categories.Clear();

        var categories = _services.MenuAdmin.Categories()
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

        var dishes = _services.MenuAdmin.DishesIn(categoryId)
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
            // **金额解析只走 Money.TryParseYuan 这一套**。
            // 原来这里是 decimal.TryParse 失败就当 0 元：输全角「１２」、带单位「12元」、
            // 「1,5」这类（中文输入法与扫码枪误输入很常见）都会静默加一条 0 元菜 ——
            // 白送一份菜，而且账面自洽，收款、对账都看不出来。
            if (!Money.TryParseYuan(CustomPrice.Text, out var priceCent))
            {
                ShowMessage("临时菜品金额填写有误 —— 请填数字（例如 12 或 12.50），且必须大于 0");
                CustomPrice.Focus();
                return;
            }

            _cart.AddCustomDish(CustomName.Text, priceCent);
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
            // 减到 0 由 ChangeQty 负责删行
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

    /// <summary>删掉这一行（不论数量多少）</summary>
    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CartRow row })
        {
            _cart.Remove(row.LineId);
            RefreshCart();
        }
    }

    /// <summary>
    /// 给这一行加/改备注（少辣 / 免葱）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>备注改成下单时手输</b>（用户要求）：菜单里不再存"菜品默认备注" ——
    /// 同一道菜这桌要少辣、那桌不要，默认值反而容易让人忘了改。
    /// </para>
    /// <para>
    /// 留空表示清除备注。改完不与其他行合并（见 <c>DraftCart.SetLineRemark</c>）——
    /// 合并会让人"刚改的那行不见了"。
    /// </para>
    /// </remarks>
    private void OnEditRemark(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CartRow row })
        {
            return;
        }

        var dialog = new TextInputDialog(
            $"「{row.DishName}」备注",
            "例如：少辣、免葱、不要香菜。留空表示没有备注。",
            row.Remark ?? string.Empty,
            required: false)
        {
            Owner = Window.GetWindow(this)
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _cart.SetLineRemark(row.LineId, dialog.Value);
        RefreshCart();
        ShowMessage(
            dialog.Value.Length == 0
                ? $"已清除「{row.DishName}」的备注"
                : $"「{row.DishName}」备注：{dialog.Value}",
            isError: false);
    }

    // ─────────────────────── 开单 ───────────────────────

    private void OnSaveOrder(object sender, RoutedEventArgs e)
    {
        try
        {
            var operatorId = _services.Session.RequireOperatorId();

            // 已经有单 → 加菜；还没有 → 开单。
            // 用 _orderId 判断而不是会话里的初始模式：
            // 新开台"开单"之后这个页面就变成了加菜模式，
            // 再点菜应当追加到同一张单上。
            if (_orderId is { } existingOrderId)
            {
                var updated = _services.Orders.AddDishes(existingOrderId, _cart, operatorId);
                _cart.ClearLinesOnly();
                RefreshCart();

                // 刷"已点菜品"，让收银员看到确实加上去了
                LoadExisting();

                // **必须刷出单按钮**：加菜后待出的种类变了（多了一批"加菜单"），
                // 不刷的话按钮还停在上一轮的"厨房单已出齐"禁用态，
                // 结果就是"加了菜却打不出加菜单"。
                RefreshKitchenButton();

                ShowMessage(
                    $"已加菜，当前合计 {Money.ToYuanWithSymbol(updated.TotalCent)}（记得出单到厨房）",
                    isError: false);
                return;
            }

            var order = _services.Orders.CreateOrder(
                _cart,
                operatorId,
                _services.Settings.App.OrderNoPrefix);

            _cart.ClearLinesOnly();
            RefreshCart();

            // 开完单**留在本页并切到加菜模式**：显示已点菜品、按钮变「加菜」。
            // 否则清空购物车会让人以为没开成，也不知道去哪儿加菜。
            AttachToOrder(order.Id, "已开单：继续点菜会自动加成加菜");

            ShowMessage(
                $"已开单 {order.OrderNo}（{TableNumber.Display(order.TableNo)}），" +
                $"合计 {Money.ToYuanWithSymbol(order.TotalCent)}　" +
                "可继续点菜加菜，或按「出单到厨房」",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowMessage(ex.Message);
        }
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
            RefreshKitchenButton();
            ShowMessage(outcome.Message, isError: outcome.IsProblem);
        }
        catch (DomainException ex)
        {
            ShowMessage($"出单失败：{ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// 按"还欠哪几种单"刷新出单按钮的文案与可用状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么按钮要写清是首菜单还是加菜单</b>：原来的按钮只写"出单到厨房"，
    /// 收银员按之前不知道这一下打出去的是首菜单还是加菜单，
    /// 也就没法判断"我这一下按对了没有"。
    /// </para>
    /// <para>
    /// 文案直接列出还欠哪几种；都出齐了就禁用并写明"已出齐"，
    /// 避免按下去什么也不发生。
    /// </para>
    /// </remarks>
    private void RefreshKitchenButton()
    {
        var detail = _orderId is { } id ? _services.Orders.GetDetail(id) : null;
        if (detail is null)
        {
            SendKitchenButton.Content = "出单到厨房";
            SendKitchenButton.IsEnabled = false;
            return;
        }

        var plan = KitchenTicketPlanner.Plan(detail.Lines);
        var labels = new List<string>();

        if (plan.Normal.Count > 0)
        {
            labels.Add("打首菜单");
        }

        if (plan.Additions.Count > 0)
        {
            labels.Add("打加菜单");
        }

        // 退菜不出纸（店家自己到厨房把那张纸拿走），所以按钮不提"退菜单"
        SendKitchenButton.Content = labels.Count == 0 ? "厨房单已出齐" : string.Join(" + ", labels);
        SendKitchenButton.IsEnabled = labels.Count > 0;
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
                line.PrintKitchen,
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

    /// <summary>
    /// 已点菜品的一行（加菜模式只读展示）。
    /// </summary>
    /// <param name="DishName">菜名</param>
    /// <param name="Qty">数量（已带单位，如 <c>2份</c>）</param>
    /// <param name="Remark">备注（没备注时为空串）</param>
    /// <param name="KitchenText">"不上厨房"提示（送厨房时为空串）</param>
    public sealed record ExistingRow(string DishName, string Qty, string Remark, string KitchenText);

    /// <summary>
    /// 购物车行（**一行 = 一道菜，数量另算**）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用户 2026-11-01 定稿：点同一样菜就是那一行的数量加一，不新起一行 ——
    /// 收银台最常见的动作是"这个再来一份"，每次点都新起一行会让核对变成数行数。
    /// 加减号也因此有意义了（一次要三份时不用点三次）。
    /// </para>
    /// <para>
    /// 备注不同仍各占一行（那是两道做法），由 <c>DraftCart</c> 的合并键保证。
    /// </para>
    /// </remarks>
    public sealed record CartRow(
        long LineId,
        string DishName,
        long Qty,
        string AmountText,
        string? Remark,
        bool PrintKitchen,
        CartLine Line)
    {
        /// <summary>备注一行（没备注时为空串，界面上那一行就是空的）</summary>
        public string RemarkText =>
            string.IsNullOrWhiteSpace(Remark) ? string.Empty : $"备注：{Remark}";

        /// <summary>
        /// 不送厨房的提示（送厨房时为空串）。
        /// </summary>
        /// <remarks>
        /// 凉菜、酒水这类菜不进厨房单，但点菜页上本来与别的菜长得一样 ——
        /// 收银员会以为"点完了厨房就会做"，结果客人等半天没上。
        /// </remarks>
        public string KitchenText => PrintKitchen ? string.Empty : "不上厨房";
    }
}
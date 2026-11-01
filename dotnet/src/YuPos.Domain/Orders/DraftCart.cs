using YuPos.Domain.Entities;

namespace YuPos.Domain.Orders;

/// <summary>
/// 购物车里的一行。
/// </summary>
/// <remarks>
/// 用 <see cref="LineId"/> 而不是菜品 id 作为行标识：同一道菜可以被加成两行
/// （不同备注，例如「小炒肉 少辣」与「小炒肉 不要辣」），
/// 界面上要能分别改数量。用菜品 id 当键会让这两行互相覆盖。
/// </remarks>
public sealed class CartLine
{
    internal CartLine(long lineId, Dish? dish, string dishName, long priceCent, long qty, string? remark, string? categoryName, bool printKitchen, bool isCustom)
    {
        LineId = lineId;
        Dish = dish;
        DishName = dishName;
        PriceCent = priceCent;
        Qty = qty;
        Remark = remark;
        CategoryName = categoryName;
        PrintKitchen = printKitchen;
        IsCustom = isCustom;

        // 单位从菜品带过来（斤/瓶/份），自定菜没有菜品记录就按"份"
        Unit = string.IsNullOrWhiteSpace(dish?.Unit) ? "份" : dish.Unit;
    }

    /// <summary>行标识（界面绑定与操作都用它）</summary>
    public long LineId { get; }

    /// <summary>下单时的单位快照（份 / 斤 / 瓶）。小票与厨房单上的数量都要带它</summary>
    public string Unit { get; }

    /// <summary>菜品；临时菜品为 null</summary>
    public Dish? Dish { get; }

    public string DishName { get; }

    public long PriceCent { get; }

    public long Qty { get; internal set; }

    public string? Remark { get; internal set; }

    /// <summary>分类名快照（下单时一并落库，出菜单按它分组）</summary>
    public string? CategoryName { get; }

    public bool PrintKitchen { get; }

    /// <summary>是否临时菜品（菜单里没有的）</summary>
    public bool IsCustom { get; }

    /// <summary>金额（分）= 单价 × 数量</summary>
    public long AmountCent => PriceCent * Qty;

    public long? DishId => Dish?.Id;
}

/// <summary>
/// 点单购物车：开单前在内存里攒的这一单。
///
/// <para>
/// <b>为什么它是领域对象而不是界面状态</b>：这里的规则（同菜合并、临时菜品置顶、
/// 停售菜拦截、金额计算）与界面无关，换一个前端（平板、扫码点餐）也得一样。
/// 放在领域层可以用单元测试守住，不必起窗口。
/// </para>
///
/// <para><b>规则</b></para>
/// <list type="bullet">
///   <item><b>同菜合并</b>：连点两次同一道菜合并成一行数量 +1，而不是两行 ——
///     收银台最常见的动作就是"这个来两份"，两行会让核对变麻烦。
///     但<b>备注不同则不合并</b>（那是两道不同的做法）。</item>
///   <item><b>临时菜品置顶</b>：与订单明细的 seq 规则一致（负数越小越靠前），
///     客人一眼能看到自己临时加的东西。</item>
///   <item><b>停售菜拦截</b>：菜单里停用的菜品不能加进购物车。</item>
/// </list>
/// </summary>
public sealed class DraftCart
{
    private readonly List<CartLine> _lines = [];
    private long _nextLineId = 1;

    /// <summary>桌号（只收纯数字，留空表示打包带走）</summary>
    public string? TableNo { get; private set; }

    /// <summary>人数（0 表示未填）</summary>
    public long PeopleCount { get; private set; }

    /// <summary>整单备注（忌口等）</summary>
    public string? Remark { get; private set; }

    /// <summary>明细，已按展示顺序排好（临时菜品置顶，其余按加入顺序）</summary>
    public IReadOnlyList<CartLine> Lines => _lines;

    public bool IsEmpty => _lines.Count == 0;

    /// <summary>有效件数合计</summary>
    public long TotalQty => _lines.Sum(static l => l.Qty);

    /// <summary>应收合计（分）</summary>
    public long TotalCent => _lines.Sum(static l => l.AmountCent);

    /// <summary>设置桌号（会做规范化与校验）</summary>
    public void SetTable(string? tableNo) => TableNo = TableNumber.Normalize(tableNo);

    public void SetPeopleCount(long count)
    {
        if (count < 0)
        {
            throw new DomainValidationException("人数不能为负数");
        }

        PeopleCount = count;
    }

    public void SetRemark(string? remark) => Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();

    /// <summary>
    /// 加入一道菜单里的菜。
    /// </summary>
    /// <param name="dish">菜品（必须启用）</param>
    /// <param name="qty">数量（正整数）</param>
    /// <param name="remark">菜品备注，可空</param>
    /// <param name="categoryName">
    /// 分类名快照。明细要存分类名而不是只存 id ——
    /// 分类改名后历史小票与出菜单仍要正确显示当时的分类。
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>同一样菜合并成一行、数量累加，备注只有一份</b>（用户 2026-11-01 定稿）：
    /// 点两次同一样菜就是那一行的数量变 2；**备注不参与合并判断** ——
    /// 一份少辣一份免葱这类要求，由店家在<b>那一条备注里写清楚</b>
    /// （比如"一份少辣一份免葱"），而不是让程序拆成两行两张纸。
    /// </para>
    /// <para>
    /// 合并时<b>不覆盖已有备注</b>：已经写好的要求不能被后续一次点击悄悄抹掉。
    /// 只有这一行还没有备注、而这次带进来了备注时才填上。
    /// 要改备注请用点菜页的「备注」按钮。
    /// </para>
    /// </remarks>
    public CartLine AddDish(Dish dish, long qty = 1, string? remark = null, string? categoryName = null)
    {
        ArgumentNullException.ThrowIfNull(dish);
        ItemChangeRules.ValidateQty(qty);

        if (!dish.IsEnabled)
        {
            throw new DomainValidationException($"菜品「{dish.Name}」已停售");
        }

        var normalizedRemark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();

        // 合并键只有菜品：同一样菜永远是一行
        var existing = _lines.FirstOrDefault(l => !l.IsCustom && l.DishId == dish.Id);

        if (existing is not null)
        {
            existing.Qty += qty;

            // 已有备注不动；原来没有才填
            if (existing.Remark is null && normalizedRemark is not null)
            {
                existing.Remark = normalizedRemark;
            }

            return existing;
        }

        var line = new CartLine(
            _nextLineId++,
            dish,
            dish.Name,
            dish.PriceCent,
            qty,
            normalizedRemark,
            string.IsNullOrWhiteSpace(categoryName) ? null : categoryName,
            dish.PrintKitchen,
            isCustom: false);

        _lines.Add(line);
        Sort();
        return line;
    }

    /// <summary>加入临时自定义菜品（菜单里没有的菜），置顶显示</summary>
    public CartLine AddCustomDish(string name, long priceCent, long qty = 1, string? remark = null)
    {
        ItemChangeRules.ValidateCustomItem(name, priceCent, qty);

        var line = new CartLine(
            _nextLineId++,
            dish: null,
            dishName: name.Trim(),
            priceCent,
            qty,
            string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            categoryName: null,
            // 临时菜品不进厨房单：让厨房口头确认比打单更可靠
            printKitchen: false,
            isCustom: true);

        _lines.Add(line);
        Sort();
        return line;
    }

    /// <summary>
    /// 给某一行加/改备注（少辣 / 免葱之类）。传空表示清除备注。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 备注是<b>下单时手输</b>的，菜单里不再存"菜品默认备注" ——
    /// 同一道菜这桌要少辣、那桌不要，默认值反而容易让人忘了改。
    /// </para>
    /// <para>
    /// 改完备注<b>不与其它行合并</b>：即便改成了与另一行完全相同（同菜同备注），
    /// 也保持两行。合并会让人"刚改的那行不见了"，收银台上这是惊吓不是便利。
    /// 明细本来就是逐行落库的，两行不影响账。
    /// </para>
    /// </remarks>
    public void SetLineRemark(long lineId, string? remark)
    {
        var line = Require(lineId);
        line.Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
    }

    /// <summary>改数量；数量为 0 视为删除该行</summary>
    public void ChangeQty(long lineId, long qty)
    {
        var line = Require(lineId);

        if (qty <= 0)
        {
            _lines.Remove(line);
            return;
        }

        line.Qty = qty;
    }

    /// <summary>删除一行</summary>
    public bool Remove(long lineId)
    {
        var line = _lines.FirstOrDefault(l => l.LineId == lineId);
        return line is not null && _lines.Remove(line);
    }

    public void Clear()
    {
        _lines.Clear();
        _nextLineId = 1;
    }

    /// <summary>清空菜品但保留桌号（"清空重来"时多数情况下桌号不用重新填）</summary>
    public void ClearLinesOnly()
    {
        _lines.Clear();
        _nextLineId = 1;
    }

    /// <summary>
    /// 转成落库用的明细行。
    /// </summary>
    /// <remarks>
    /// <c>seq</c> 只给临时菜品负数（置顶），其余留 0 由 id 决定顺序 ——
    /// 与订单明细的展示规则一致，不在这里发明第二套顺序规则。
    /// </remarks>
    public IReadOnlyList<OrderItem> ToOrderItems()
    {
        var seq = 0L;
        var rows = new List<OrderItem>(_lines.Count);

        foreach (var line in _lines)
        {
            rows.Add(new OrderItem
            {
                DishId = line.DishId,
                DishName = line.DishName,
                CategoryId = line.Dish?.CategoryId,
                CategoryName = line.CategoryName,
                PriceCent = line.PriceCent,
                Qty = line.Qty,
                AmountCent = line.AmountCent,
                Unit = line.Unit,
                Remark = line.Remark,
                PrintKitchen = line.PrintKitchen,
                KitchenPrinterId = line.Dish?.KitchenPrinterId,
                IsCustom = line.IsCustom,
                Seq = line.IsCustom ? --seq : 0,
                ChangeType = ItemChangeType.Normal
            });
        }

        return rows;
    }

    /// <summary>开单前的整体校验（金额必须大于 0）</summary>
    public void EnsureValidForCheckout()
    {
        if (IsEmpty)
        {
            throw new DomainValidationException("请至少选择一个菜品");
        }

        ItemChangeRules.ValidateOrderTotal(TotalCent);
    }

    private CartLine Require(long lineId) =>
        _lines.FirstOrDefault(l => l.LineId == lineId)
        ?? throw new DomainNotFoundException("该菜品不在购物车里");

    /// <summary>
    /// 展示顺序：临时菜品置顶（后加的排更前），其余保持加入顺序。
    /// </summary>
    /// <remarks>
    /// 用 <c>OrderBy</c> 而不是原地排序：<c>List.Sort</c> 不是稳定排序，
    /// 会把"其余按加入顺序"打乱 —— 收银员按加入顺序核对更自然。
    /// </remarks>
    private void Sort()
    {
        var ordered = _lines
            .OrderBy(l => l.IsCustom ? 0 : 1)
            // 临时菜品：后加的排更前（与订单明细的负 seq 规则一致）
            .ThenByDescending(l => l.IsCustom ? l.LineId : 0)
            .ThenBy(l => l.LineId)
            .ToArray();

        _lines.Clear();
        _lines.AddRange(ordered);
    }
}

using System.Globalization;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Menu;

/// <summary>
/// 菜单维护：分类与菜品。
///
/// <para><b>两条设计原则</b>：</para>
/// <list type="number">
///   <item><b>能停用就别删除</b>。菜名会写进订单明细与小票；
///     删掉一道卖过的菜，历史单据上的 <c>dish_id</c> 就成了悬空引用。
///     所以被订单用过的菜品只能停用（不显示在点菜页，但历史单据完好）。</item>
///   <item><b>能改就别重建</b>。改价、改名都直接改原行 ——
///     菜品 id 不变，历史订单的引用继续有效。</item>
/// </list>
/// </summary>
public sealed class MenuService
{
    private readonly Repositories _repos;

    public MenuService(Repositories repositories) =>
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));

    // ─────────────────────────── 分类 ───────────────────────────

    /// <summary>全部分类（按排序号）</summary>
    public IReadOnlyList<Category> Categories(bool includeDisabled = false) =>
        [.. _repos.Categories.All()
            .Where(c => includeDisabled || c.IsEnabled)
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)];

    public Category AddCategory(string name)
    {
        var trimmed = RequireName(name, "分类名");

        if (_repos.Categories.All().Any(c => string.Equals(c.Name, trimmed, StringComparison.Ordinal)))
        {
            throw new DomainValidationException($"已经有叫「{trimmed}」的分类了");
        }

        var category = new Category
        {
            Name = trimmed,
            SortNo = NextSortNo(_repos.Categories.All().Select(c => c.SortNo)),
            IsEnabled = true,
            CreatedAt = AppTime.ToDbText(DateTime.Now)
        };

        category.Id = _repos.Categories.Insert(category);
        return category;
    }

    public void RenameCategory(long categoryId, string name)
    {
        var category = RequireCategory(categoryId);
        var trimmed = RequireName(name, "分类名");

        if (_repos.Categories.All().Any(c =>
                c.Id != categoryId && string.Equals(c.Name, trimmed, StringComparison.Ordinal)))
        {
            throw new DomainValidationException($"已经有叫「{trimmed}」的分类了");
        }

        category.Name = trimmed;
        category.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Categories.Update(category, categoryId);
    }

    /// <summary>停用 / 启用分类（停用后点菜页看不到它下面的菜）</summary>
    public void SetCategoryEnabled(long categoryId, bool enabled)
    {
        var category = RequireCategory(categoryId);
        category.IsEnabled = enabled;
        category.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Categories.Update(category, categoryId);
    }

    /// <summary>
    /// 删除分类。
    /// </summary>
    /// <remarks>
    /// <b>分类下面还有菜就不让删</b>：菜品挂在分类上（外键），
    /// 也避免"顺手删掉分类、连带一屏菜消失"这种事。
    /// 要腾地方就先把菜移走或停用分类。
    /// </remarks>
    public void DeleteCategory(long categoryId)
    {
        var category = RequireCategory(categoryId);

        var dishes = _repos.Dishes.All().Count(d => d.CategoryId == categoryId);
        if (dishes > 0)
        {
            throw new DomainStateException(
                $"「{category.Name}」下面还有 {dishes} 道菜，不能删除；请先处理这些菜，或改成停用");
        }

        _repos.Categories.Delete(categoryId);
    }

    /// <summary>上下移动分类顺序</summary>
    public void MoveCategory(long categoryId, int delta)
    {
        var all = Categories(includeDisabled: true);
        var index = all.ToList().FindIndex(c => c.Id == categoryId);
        if (index < 0)
        {
            throw new DomainNotFoundException("分类不存在");
        }

        var target = index + delta;
        if (target < 0 || target >= all.Count)
        {
            return;
        }

        // 交换排序号（写回两行，保证排序稳定）
        var now = AppTime.ToDbText(DateTime.Now);
        var current = all[index];
        var other = all[target];

        var (a, b) = (current.SortNo, other.SortNo);
        current.SortNo = b;
        other.SortNo = a;

        current.UpdatedAt = now;
        other.UpdatedAt = now;

        _repos.Categories.Update(current, current.Id);
        _repos.Categories.Update(other, other.Id);

        // 两个排序号相同时交换是无效的，补一次重排
        if (a == b)
        {
            Renumber();
        }
    }

    // ─────────────────────────── 菜品 ───────────────────────────

    public IReadOnlyList<Dish> DishesIn(long categoryId, bool includeDisabled = false) =>
        [.. _repos.Dishes.All()
            .Where(d => d.CategoryId == categoryId && (includeDisabled || d.IsEnabled))
            .OrderBy(d => d.SortNo)
            .ThenBy(d => d.Id)];

    /// <summary>全部菜品（点菜页与统计用）</summary>
    public IReadOnlyList<Dish> AllDishes(bool includeDisabled = false) =>
        [.. _repos.Dishes.All()
            .Where(d => includeDisabled || d.IsEnabled)
            .OrderBy(d => d.CategoryId)
            .ThenBy(d => d.SortNo)
            .ThenBy(d => d.Id)];

    /// <summary>
    /// 新增菜品。
    /// </summary>
    /// <param name="categoryId">所属分类</param>
    /// <param name="name">菜名</param>
    /// <param name="priceCent">售价（分）</param>
    /// <param name="unit">单位（份 / 斤 / 瓶）</param>
    /// <param name="printKitchen">是否送厨房</param>
    /// <param name="code">助记码 / 条码，可空</param>
    /// <param name="kitchenPrinterId">指定出品口，可空（空=按分类绑定或默认厨房机）</param>
    /// <param name="remark">
    /// 菜品备注，可空。<b>界面上已不再暴露</b>（用户要求"菜品的默认备注也不需要，
    /// 备注改成点菜时手输"）。参数与数据库列都保留：一是老数据里可能有值，
    /// 二是将来若要"默认备注"也还在这里。新录入的菜一律为 null。
    /// </param>
    public Dish AddDish(
        long categoryId,
        string name,
        long priceCent,
        string unit = "份",
        bool printKitchen = true,
        string? code = null,
        long? kitchenPrinterId = null,
        string? remark = null)
    {
        _ = RequireCategory(categoryId);
        var trimmed = RequireName(name, "菜名");
        RequirePrice(priceCent);
        RequireUnit(unit);
        RequireDishNameUnique(categoryId, trimmed, excludeDishId: null);

        var dish = new Dish
        {
            CategoryId = categoryId,
            Name = trimmed,
            Code = string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            PriceCent = priceCent,
            Unit = unit.Trim(),
            PrintKitchen = printKitchen,
            KitchenPrinterId = kitchenPrinterId,
            IsEnabled = true,
            SortNo = NextSortNo(DishesIn(categoryId, includeDisabled: true).Select(d => d.SortNo)),
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim(),
            CreatedAt = AppTime.ToDbText(DateTime.Now)
        };

        dish.Id = _repos.Dishes.Insert(dish);
        return dish;
    }

    /// <summary>修改菜品（id 不变，历史订单的引用继续有效）</summary>
    public void UpdateDish(
        long dishId,
        string name,
        long priceCent,
        string unit,
        bool printKitchen,
        string? code = null,
        long? kitchenPrinterId = null,
        string? remark = null)
    {
        var dish = RequireDish(dishId);
        var trimmed = RequireName(name, "菜名");

        RequirePrice(priceCent);
        RequireUnit(unit);
        RequireDishNameUnique(dish.CategoryId, trimmed, excludeDishId: dishId);

        dish.Name = trimmed;
        dish.PriceCent = priceCent;
        dish.Unit = unit.Trim();
        dish.PrintKitchen = printKitchen;
        dish.Code = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        dish.KitchenPrinterId = kitchenPrinterId;
        dish.Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();
        dish.UpdatedAt = AppTime.ToDbText(DateTime.Now);

        _repos.Dishes.Update(dish, dishId);
    }

    public void SetDishEnabled(long dishId, bool enabled)
    {
        var dish = RequireDish(dishId);
        dish.IsEnabled = enabled;
        dish.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Dishes.Update(dish, dishId);
    }

    /// <summary>把菜品移到另一个分类</summary>
    public void MoveDishToCategory(long dishId, long categoryId)
    {
        var dish = RequireDish(dishId);
        _ = RequireCategory(categoryId);

        if (dish.CategoryId == categoryId)
        {
            return;
        }

        // 目标分类里已有同名菜 → 移过去会撞唯一索引，先拦下来给个人话
        RequireDishNameUnique(categoryId, dish.Name, excludeDishId: dishId);

        dish.CategoryId = categoryId;
        dish.SortNo = NextSortNo(DishesIn(categoryId, includeDisabled: true).Select(d => d.SortNo));
        dish.UpdatedAt = AppTime.ToDbText(DateTime.Now);
        _repos.Dishes.Update(dish, dishId);
    }

    /// <summary>
    /// 删除菜品。
    /// </summary>
    /// <remarks>
    /// <b>卖过的菜不能删</b>：订单明细里有 <c>dish_id</c> 外键，
    /// 删掉会让历史单据引用悬空（虽然明细里存了菜名快照，
    /// 但"这道菜卖过多少"这类统计就断了）。
    /// 卖过的菜请用停用 —— 点菜页看不到，历史数据完好。
    /// </remarks>
    public void DeleteDish(long dishId)
    {
        var dish = RequireDish(dishId);

        var used = _repos.OrderItems.All().Count(i => i.DishId == dishId);
        if (used > 0)
        {
            throw new DomainStateException(
                $"「{dish.Name}」已经卖出过 {used} 次，不能删除；请改成停用（点菜页不再显示，历史单据不受影响）");
        }

        _repos.Dishes.Delete(dishId);
    }

    /// <summary>上下移动菜品顺序</summary>
    public void MoveDish(long dishId, int delta)
    {
        var dish = RequireDish(dishId);
        var all = DishesIn(dish.CategoryId, includeDisabled: true);
        var index = all.ToList().FindIndex(d => d.Id == dishId);
        var target = index + delta;

        if (index < 0 || target < 0 || target >= all.Count)
        {
            return;
        }

        var other = all[target];
        (dish.SortNo, other.SortNo) = (other.SortNo, dish.SortNo);

        var now = AppTime.ToDbText(DateTime.Now);
        dish.UpdatedAt = now;
        other.UpdatedAt = now;

        _repos.Dishes.Update(dish, dish.Id);
        _repos.Dishes.Update(other, other.Id);
    }

    // ─────────────────────────── 校验 ───────────────────────────

    private static string RequireName(string? name, string what)
    {
        var trimmed = (name ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException($"{what}不能为空");
        }

        return trimmed.Length > 20
            ? throw new DomainValidationException($"{what}过长（最多 20 个字）")
            : trimmed;
    }

    /// <summary>售价必须非负。允许 0（赠品、按位收费的配菜）。</summary>
    private static void RequirePrice(long priceCent) =>
        _ = priceCent >= 0
            ? true
            : throw new DomainValidationException("售价不能是负数");

    private static void RequireUnit(string? unit)
    {
        var trimmed = (unit ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            throw new DomainValidationException("单位不能为空（份 / 斤 / 瓶）");
        }

        if (trimmed.Length > 4)
        {
            throw new DomainValidationException("单位过长（最多 4 个字）");
        }
    }

    /// <summary>
    /// 同一分类里不许有同名菜。
    /// </summary>
    /// <remarks>
    /// 库里也有唯一索引（<c>ux_dish_name_category</c>）兜底，
    /// 但那里报出来的是英文的 SQLite 约束错误，界面上没法看，所以这里先拦一道。
    /// </remarks>
    private void RequireDishNameUnique(long categoryId, string name, long? excludeDishId)
    {
        var clash = _repos.Dishes.All().Any(d =>
            d.CategoryId == categoryId
            && (excludeDishId is null || d.Id != excludeDishId)
            && string.Equals(d.Name, name, StringComparison.Ordinal));

        if (clash)
        {
            throw new DomainValidationException($"这个分类里已经有「{name}」了");
        }
    }

    private Category RequireCategory(long categoryId) =>
        _repos.Categories.GetByKey(categoryId) ?? throw new DomainNotFoundException("分类不存在");

    private Dish RequireDish(long dishId) =>
        _repos.Dishes.GetByKey(dishId) ?? throw new DomainNotFoundException("菜品不存在");

    internal static long NextSortNo(IEnumerable<long> existing)
    {
        var max = existing.Select(v => (long?)v).Max() ?? 0;
        return max + 1;
    }

    /// <summary>把排序号重排成 1,2,3…（顺序号重复过之后用来恢复）</summary>
    private void Renumber()
    {
        var now = AppTime.ToDbText(DateTime.Now);
        var ordered = Categories(includeDisabled: true);

        for (var i = 0; i < ordered.Count; i++)
        {
            var category = ordered[i];
            var sortNo = i + 1L;

            if (category.SortNo == sortNo)
            {
                continue;
            }

            category.SortNo = sortNo;
            category.UpdatedAt = now;
            _repos.Categories.Update(category, category.Id);
        }
    }

    /// <summary>
    /// 把"元"文本转成分。界面输入用。
    /// </summary>
    /// <remarks>
    /// 接受 <c>28</c> / <c>28.5</c> / <c>28.50</c>；
    /// 拒绝空、负数、超过两位小数（避免"28.567"这种悄悄被四舍五入的钱）。
    /// </remarks>
    public static bool TryParseYuan(string? text, out long cents)
    {
        cents = 0;

        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (!decimal.TryParse(trimmed, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var yuan))
        {
            return false;
        }

        if (yuan < 0 || yuan > 99999)
        {
            return false;
        }

        // 超过两位小数直接拒绝：宁可让用户改，也不要悄悄改他的钱
        if (decimal.Round(yuan, 2) != yuan)
        {
            return false;
        }

        cents = Money.FromYuan(yuan);
        return true;
    }
}

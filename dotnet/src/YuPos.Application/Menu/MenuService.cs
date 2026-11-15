using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Application.Menu;

/// <summary>
/// 菜单维护：分类与菜品。
///
/// <para><b>数据在哪</b>：菜单文件（<c>menu.json</c>），由 <see cref="MenuCatalog"/> 在内存里持有。
/// 数据库里的 <c>category</c> / <c>dish</c> 两张表<b>不再是菜单的存放地</b> ——
/// 那样店主改个价还得开工具写 SQL，而改价是最常做的事。</para>
///
/// <para><b>两条设计原则</b>：</para>
/// <list type="number">
///   <item><b>能停用就别删除</b>。菜名会写进订单明细与小票；
///     删掉一道卖过的菜，历史单据上的 <c>dish_id</c> 就成了悬空引用。
///     所以被订单用过的菜品只能停用（不显示在点菜页，但历史单据完好）。</item>
///   <item><b>能改就别重建</b>。改价、改名都直接改原行 ——
///     菜品 id 不变，历史订单的引用继续有效。</item>
/// </list>
///
/// <para><b>验证与落盘顺序</b>：所有写操作都是"校验 → 写文件 → 成功后才改内存"，
/// 写盘失败会原样抛出，绝不让界面显示一个没写进去的"已保存"。</para>
/// </summary>
public sealed class MenuService
{
    private readonly MenuCatalog _catalog;
    private readonly Repositories _repos;

    public MenuService(MenuCatalog catalog, Repositories repositories)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
    }

    /// <summary>菜单文件的实际路径（界面上要显示出来）</summary>
    public string FilePath => _catalog.Path;

    /// <summary>重新从磁盘读菜单（有人在记事本里改完保存了，不用重启程序）</summary>
    public void Reload() => _catalog.ReloadFromDisk();

    /// <summary>导出成文本（写文件的事由界面做：这样服务层不碰文件对话框）</summary>
    public string ExportText() => MenuFile.Serialize(_catalog.Snapshot());

    /// <summary>
    /// 导入一份菜单文本（覆盖式）。
    /// </summary>
    /// <remarks>
    /// <b>先整份校验再落盘</b>：导入是"一次换掉全部菜单"，写坏了店主当场就没法点菜了。
    /// 所以顺序是 解析校验 → 原子写（自动留 .bak）→ 成功后内存才换新；
    /// 解析失败时现有菜单与磁盘文件一个字都不动。
    /// </remarks>
    /// <exception cref="DomainValidationException">内容不合法（会说明是哪条不对）</exception>
    public void Import(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        // 走 Parse 的完整校验（格式版本 / 重名 / 重号 / 价格 / 分类存在）
        _catalog.Replace(MenuFile.Parse(json));
    }

    // ─────────────────────────── 分类 ───────────────────────────

    /// <summary>全部分类（按排序号）</summary>
    public IReadOnlyList<Category> Categories(bool includeDisabled = false) =>
        [.. _catalog.Categories
            .Where(c => includeDisabled || c.IsEnabled)
            .OrderBy(c => c.SortNo)
            .ThenBy(c => c.Id)
            .Select(ToEntity)];

    public Category AddCategory(string name)
    {
        var trimmed = RequireName(name, "分类名");

        var row = new CategoryRow(
            _catalog.NextCategoryId(),
            trimmed,
            NextSortNo(_catalog.Categories.Select(c => c.SortNo)),
            true);

        _catalog.Mutate(document =>
        {
            RequireCategoryNameUnique(document, trimmed, excludeId: null);

            return document with { Categories = [.. document.Categories, row] };
        });

        return ToEntity(row);
    }

    public void RenameCategory(long categoryId, string name)
    {
        var trimmed = RequireName(name, "分类名");

        _catalog.Mutate(document =>
        {
            _ = FindCategory(document, categoryId);
            RequireCategoryNameUnique(document, trimmed, excludeId: categoryId);

            return document with
            {
                Categories =
                [
                    .. document.Categories.Select(c => c.Id == categoryId ? c with { Name = trimmed } : c)
                ]
            };
        });
    }

    /// <summary>停用 / 启用分类（停用后点菜页看不到它下面的菜）</summary>
    public void SetCategoryEnabled(long categoryId, bool enabled) =>
        _catalog.Mutate(document =>
        {
            var category = FindCategory(document, categoryId);

            return document with
            {
                Categories =
                [
                    .. document.Categories.Select(c => c.Id == category.Id ? c with { IsEnabled = enabled } : c)
                ]
            };
        });

    /// <summary>
    /// 删除分类。
    /// </summary>
    /// <remarks>
    /// <b>分类下面还有菜就不让删</b>：菜品挂在分类上，
    /// 也避免"顺手删掉分类、连带一屏菜消失"这种事。
    /// 要腾地方就先把菜移走或停用分类。
    /// </remarks>
    public void DeleteCategory(long categoryId) =>
        _catalog.Mutate(document =>
        {
            var category = FindCategory(document, categoryId);

            var dishes = document.Dishes.Count(d => d.CategoryId == categoryId);
            if (dishes > 0)
            {
                throw new DomainStateException(
                    $"「{category.Name}」下面还有 {dishes} 道菜，不能删除；请先处理这些菜，或改成停用");
            }

            return document with
            {
                Categories = [.. document.Categories.Where(c => c.Id != categoryId)]
            };
        });

    /// <summary>上下移动分类顺序</summary>
    public void MoveCategory(long categoryId, int delta) =>
        _catalog.Mutate(document =>
        {
            var ordered = document.Categories
                .OrderBy(c => c.SortNo)
                .ThenBy(c => c.Id)
                .ToList();

            var index = ordered.FindIndex(c => c.Id == categoryId);
            if (index < 0)
            {
                throw new DomainNotFoundException("分类不存在");
            }

            var target = index + delta;
            if (target < 0 || target >= ordered.Count)
            {
                return document;
            }

            // 交换排序号（写回两行，保证排序稳定）
            var current = ordered[index];
            var other = ordered[target];

            var changed = new Dictionary<long, long>
            {
                [current.Id] = other.SortNo,
                [other.Id] = current.SortNo
            };

            // 两个排序号相同时交换是无效的，改成按当前位置重排 1,2,3…
            if (current.SortNo == other.SortNo)
            {
                for (var i = 0; i < ordered.Count; i++)
                {
                    changed[ordered[i].Id] = i + 1L;
                }
            }

            return document with
            {
                Categories =
                [
                    .. document.Categories.Select(c => changed.TryGetValue(c.Id, out var sortNo)
                        ? c with { SortNo = sortNo }
                        : c)
                ]
            };
        });

    // ─────────────────────────── 菜品 ───────────────────────────

    public IReadOnlyList<Dish> DishesIn(long categoryId, bool includeDisabled = false) =>
        [.. _catalog.Dishes
            .Where(d => d.CategoryId == categoryId && (includeDisabled || d.IsEnabled))
            .OrderBy(d => d.SortNo)
            .ThenBy(d => d.Id)
            .Select(ToEntity)];

    /// <summary>全部菜品（点菜页与统计用）</summary>
    public IReadOnlyList<Dish> AllDishes(bool includeDisabled = false) =>
        [.. _catalog.Dishes
            .Where(d => includeDisabled || d.IsEnabled)
            .OrderBy(d => d.CategoryId)
            .ThenBy(d => d.SortNo)
            .ThenBy(d => d.Id)
            .Select(ToEntity)];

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
    /// 菜品备注。<b>界面已不再暴露，菜单文件也不存</b>（备注改成点菜时手输）。
    /// 参数保留只为不改调用方。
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
        var trimmed = RequireName(name, "菜名");
        RequirePrice(priceCent);
        RequireUnit(unit);
        _ = remark;

        var row = new DishRow(
            _catalog.NextDishId(),
            categoryId,
            trimmed,
            Money.ToYuanText(priceCent),
            unit.Trim(),
            string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            printKitchen,
            kitchenPrinterId,
            true,
            NextSortNo(_catalog.Dishes.Where(d => d.CategoryId == categoryId).Select(d => d.SortNo)));

        _catalog.Mutate(document =>
        {
            _ = FindCategory(document, categoryId);
            RequireDishNameUnique(document, categoryId, trimmed, excludeDishId: null);

            return document with { Dishes = [.. document.Dishes, row] };
        });

        return ToEntity(row);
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
        var trimmed = RequireName(name, "菜名");
        RequirePrice(priceCent);
        RequireUnit(unit);
        _ = remark;

        _catalog.Mutate(document =>
        {
            var dish = FindDish(document, dishId);

            RequireDishNameUnique(document, dish.CategoryId, trimmed, excludeDishId: dishId);

            var updated = dish with
            {
                Name = trimmed,
                PriceYuan = Money.ToYuanText(priceCent),
                Unit = unit.Trim(),
                PrintKitchen = printKitchen,
                Code = string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
                KitchenPrinterId = kitchenPrinterId
            };

            return document with { Dishes = ReplaceDish(document.Dishes, updated) };
        });
    }

    public void SetDishEnabled(long dishId, bool enabled) =>
        _catalog.Mutate(document =>
        {
            var dish = FindDish(document, dishId);

            return document with { Dishes = ReplaceDish(document.Dishes, dish with { IsEnabled = enabled }) };
        });

    /// <summary>把菜品移到另一个分类</summary>
    public void MoveDishToCategory(long dishId, long categoryId) =>
        _catalog.Mutate(document =>
        {
            var dish = FindDish(document, dishId);
            _ = FindCategory(document, categoryId);

            if (dish.CategoryId == categoryId)
            {
                return document;
            }

            // 目标分类里已有同名菜 —— 先拦下来给个人话
            RequireDishNameUnique(document, categoryId, dish.Name, excludeDishId: dishId);

            var moved = dish with
            {
                CategoryId = categoryId,
                SortNo = NextSortNo(document.Dishes
                    .Where(d => d.CategoryId == categoryId)
                    .Select(d => d.SortNo))
            };

            return document with { Dishes = ReplaceDish(document.Dishes, moved) };
        });

    /// <summary>
    /// 删除菜品。
    /// </summary>
    /// <remarks>
    /// <b>卖过的菜不能删</b>：订单明细里记着 <c>dish_id</c>，
    /// 删掉会让历史单据的引用悬空（虽然明细里存了菜名快照，
    /// 但"这道菜卖过多少"这类统计就断了）。
    /// 卖过的菜请用停用 —— 点菜页看不到，历史数据完好。
    /// </remarks>
    public void DeleteDish(long dishId)
    {
        var used = _repos.OrderItems.CountByDish(dishId);
        if (used > 0)
        {
            var name = _catalog.Dishes.FirstOrDefault(d => d.Id == dishId)?.Name ?? $"#{dishId}";

            throw new DomainStateException(
                $"「{name}」已经卖出过 {used} 次，不能删除；请改成停用（点菜页不再显示，历史单据不受影响）");
        }

        _catalog.Mutate(document =>
        {
            _ = FindDish(document, dishId);

            return document with { Dishes = [.. document.Dishes.Where(d => d.Id != dishId)] };
        });
    }

    /// <summary>上下移动菜品顺序</summary>
    public void MoveDish(long dishId, int delta) =>
        _catalog.Mutate(document =>
        {
            var dish = FindDish(document, dishId);

            var ordered = document.Dishes
                .Where(d => d.CategoryId == dish.CategoryId)
                .OrderBy(d => d.SortNo)
                .ThenBy(d => d.Id)
                .ToList();

            var index = ordered.FindIndex(d => d.Id == dishId);
            if (index < 0)
            {
                throw new DomainNotFoundException("菜品不存在");
            }

            var target = index + delta;
            if (target < 0 || target >= ordered.Count)
            {
                return document;
            }

            var other = ordered[target];

            var changed = new Dictionary<long, long>
            {
                [dish.Id] = other.SortNo,
                [other.Id] = dish.SortNo
            };

            if (dish.SortNo == other.SortNo)
            {
                for (var i = 0; i < ordered.Count; i++)
                {
                    changed[ordered[i].Id] = i + 1L;
                }
            }

            return document with
            {
                Dishes =
                [
                    .. document.Dishes.Select(d => changed.TryGetValue(d.Id, out var sortNo)
                        ? d with { SortNo = sortNo }
                        : d)
                ]
            };
        });

    /// <summary>
    /// 某台打印机被删掉之后，把菜单里指向它的出品口清空。
    /// </summary>
    /// <returns>受影响的菜品数</returns>
    /// <remarks>
    /// 不清的话菜单文件里会留下一个指向不存在打印机的 id：
    /// 那几道菜以后要么打不出来，要么被兜底到默认厨房机而不自知。
    /// </remarks>
    public int ClearKitchenPrinter(long printerId)
    {
        var affected = _catalog.Dishes.Count(d => d.KitchenPrinterId == printerId);

        if (affected == 0)
        {
            return 0;
        }

        _catalog.Mutate(document => document with
        {
            Dishes =
            [
                .. document.Dishes.Select(d => d.KitchenPrinterId == printerId
                    ? d with { KitchenPrinterId = null }
                    : d)
            ]
        });

        return affected;
    }

    /// <summary>分类是否存在（别的模块要校验分类 id 时用）</summary>
    public bool CategoryExists(long categoryId) =>
        _catalog.Categories.Any(c => c.Id == categoryId);

    // ───────────────────── 分类 → 出品口绑定 ─────────────────────

    /// <summary>某分类绑定的出品口 id</summary>
    public IReadOnlyList<long> PrinterIdsOf(long categoryId) =>
        [.. _catalog.CategoryPrinters
            .Where(link => link.CategoryId == categoryId)
            .Select(link => link.PrinterId)
            .Distinct()
            .Order()];

    /// <summary>绑定了某台打印机的分类 id</summary>
    public IReadOnlyList<long> CategoryIdsOf(long printerId) =>
        [.. _catalog.CategoryPrinters
            .Where(link => link.PrinterId == printerId)
            .Select(link => link.CategoryId)
            .Distinct()
            .Order()];

    /// <summary>绑定 / 解除绑定（分类 → 出品口）。一个分类可以绑多台，实现一菜多打。</summary>
    public void BindPrinter(long categoryId, long printerId, bool bound) =>
        _catalog.Mutate(document =>
        {
            _ = FindCategory(document, categoryId);

            var rest = document.Bindings
                .Where(link => link.CategoryId != categoryId || link.PrinterId != printerId)
                .ToList();

            if (bound)
            {
                rest.Add(new CategoryPrinterRow(categoryId, printerId));
            }

            return document with { CategoryPrinters = rest };
        });

    /// <summary>清掉某台打印机的全部绑定（删打印机时用）</summary>
    /// <returns>受影响的分类数</returns>
    public int ClearPrinterBindings(long printerId)
    {
        var affected = CategoryIdsOf(printerId).Count;

        if (affected == 0)
        {
            return 0;
        }

        _catalog.Mutate(document => document with
        {
            CategoryPrinters = [.. document.Bindings.Where(link => link.PrinterId != printerId)]
        });

        return affected;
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

    /// <summary>分类名全局唯一（分类是页签，重名分不清是哪一类）</summary>
    private static void RequireCategoryNameUnique(MenuDocument document, string name, long? excludeId)
    {
        var clash = document.Categories.Any(c =>
            (excludeId is null || c.Id != excludeId)
            && string.Equals(c.Name, name, StringComparison.Ordinal));

        if (clash)
        {
            throw new DomainValidationException($"已经有叫「{name}」的分类了");
        }
    }

    /// <summary>
    /// 同一分类里不许有同名菜。
    /// </summary>
    /// <remarks>
    /// 菜单文件解析也会拦这一条（它是最后一道闸）；这里先拦是因为
    /// 服务层的报错更贴界面语境，而且能在写盘之前就把话说清楚。
    /// </remarks>
    private static void RequireDishNameUnique(
        MenuDocument document,
        long categoryId,
        string name,
        long? excludeDishId)
    {
        var clash = document.Dishes.Any(d =>
            d.CategoryId == categoryId
            && (excludeDishId is null || d.Id != excludeDishId)
            && string.Equals(d.Name, name, StringComparison.Ordinal));

        if (clash)
        {
            throw new DomainValidationException($"这个分类里已经有「{name}」了");
        }
    }

    private static CategoryRow FindCategory(MenuDocument document, long categoryId) =>
        document.Categories.FirstOrDefault(c => c.Id == categoryId)
        ?? throw new DomainNotFoundException("分类不存在");

    private static DishRow FindDish(MenuDocument document, long dishId) =>
        document.Dishes.FirstOrDefault(d => d.Id == dishId)
        ?? throw new DomainNotFoundException("菜品不存在");

    private static IReadOnlyList<DishRow> ReplaceDish(IReadOnlyList<DishRow> dishes, DishRow updated) =>
        [.. dishes.Select(d => d.Id == updated.Id ? updated : d)];

    internal static long NextSortNo(IEnumerable<long> existing)
    {
        var max = existing.Select(v => (long?)v).Max() ?? 0;
        return max + 1;
    }

    // ─────────────────────── 文件行 → 领域实体 ───────────────────────

    /// <remarks>
    /// 菜单实体如今只是"给界面和订单用的形状"，不再对应数据库行：
    /// 文件里没有创建/更新时间，所以 <c>CreatedAt</c> 留空、
    /// <c>UpdatedAt</c> 与 <c>Remark</c> 恒为 null（界面上本来也不再展示）。
    /// </remarks>
    private static Category ToEntity(CategoryRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        SortNo = row.SortNo,
        IsEnabled = row.IsEnabled,
        CreatedAt = string.Empty
    };

    private static Dish ToEntity(DishRow row) => new()
    {
        Id = row.Id,
        CategoryId = row.CategoryId,
        Name = row.Name,
        Code = row.Code,
        PriceCent = Cents(row.PriceYuan),
        Unit = row.Unit,
        PrintKitchen = row.PrintKitchen,
        KitchenPrinterId = row.KitchenPrinterId,
        IsEnabled = row.IsEnabled,
        SortNo = row.SortNo,
        CreatedAt = string.Empty
    };

    /// <summary>把文件里的"元"文本读成分（文件解析时已校验过，这里只是翻译）</summary>
    private static long Cents(string priceYuan) =>
        Money.TryParseYuan(priceYuan, out var cents)
            ? cents
            : throw new DomainValidationException($"价格「{priceYuan}」看不懂（应形如 28.00）");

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

        if (!decimal.TryParse(trimmed, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var yuan))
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

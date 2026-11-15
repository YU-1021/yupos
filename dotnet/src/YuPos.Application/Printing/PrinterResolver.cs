using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Domain.Entities;

namespace YuPos.Application.Printing;

/// <summary>
/// 挑打印机。
///
/// <para>
/// 规则与旧版一致：先找该用途下"默认且启用"的，没有就退到该用途下任意一台启用的，
/// 都没有则返回 null（由调用方决定"回退系统打印"还是"提示未配置"）。
/// </para>
///
/// <para>
/// <b>刻意不做"随便挑一台"</b>：把厨房单打到小票机上、或把 58mm 的单据打到 A4 激光机上，
/// 都是只有到店里才会发现的错误，而且顾客可能已经拿着错单走了。
/// 找不到就明确说找不到。
/// </para>
/// </summary>
public sealed class PrinterResolver
{
    private readonly Repositories _repos;
    private readonly MenuCatalog _menu;

    public PrinterResolver(Repositories repositories, MenuCatalog menu)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _menu = menu ?? throw new ArgumentNullException(nameof(menu));
    }

    /// <summary>小票机（打顾客小票与出菜单）</summary>
    public Printer? Receipt() => Resolve(PrinterUsage.Receipt);

    /// <summary>厨房机（打厨房单）</summary>
    public Printer? Kitchen() => Resolve(PrinterUsage.Kitchen);

    /// <summary>按用途挑一台</summary>
    public Printer? Resolve(string usage) => Resolve(usage, categoryId: null);

    /// <summary>
    /// 按用途（必要时再按分类）挑一台。
    /// </summary>
    /// <param name="usage">用途：receipt / kitchen</param>
    /// <param name="categoryId">分类 id；给了就优先用该分类绑定的出品口</param>
    public Printer? Resolve(string usage, long? categoryId)
    {
        var candidates = _repos.Printers.All()
            .Where(p => p.IsEnabled && string.Equals(p.Usage, usage, StringComparison.Ordinal))
            .ToArray();

        if (candidates.Length == 0)
        {
            return null;
        }

        // 分类 → 打印机绑定：某类菜指定走某个出品口（例如烧烤走烧烤档）
        // 绑定放在 menu.json 里（跟着菜单走），打印机本身还在库里（下一步搬）
        if (categoryId is { } id)
        {
            var bound = _menu.CategoryPrinters
                .Where(link => link.CategoryId == id)
                .Select(link => link.PrinterId)
                .ToHashSet();

            var boundPrinter = candidates
                .Where(p => bound.Contains(p.Id))
                .OrderByDescending(p => p.IsDefault)
                .ThenBy(p => p.Id)
                .FirstOrDefault();

            if (boundPrinter is not null)
            {
                return boundPrinter;
            }
        }

        return candidates
            .OrderByDescending(p => p.IsDefault)
            .ThenBy(p => p.Id)
            .First();
    }

    /// <summary>所有启用的打印机（设置页展示用）</summary>
    public IReadOnlyList<Printer> All() =>
        _repos.Printers.All().OrderBy(p => p.Usage, StringComparer.Ordinal).ThenBy(p => p.Id).ToArray();
}

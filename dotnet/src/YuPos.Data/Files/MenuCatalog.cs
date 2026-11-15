using YuPos.Domain.Runtime;

namespace YuPos.Data.Files;

/// <summary>
/// 菜单的进程内模型：从 <c>menu.json</c> 读进来，改完再写回去。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是菜单的唯一真相</b>：程序启动时载入（文件不存在则先从数据库导出一次），
/// 之后所有菜单读写都走这里，数据库里的菜单表不再参与。
/// </para>
/// <para>
/// <b>为什么做成"读一次进内存 + 写时落盘"</b>：菜单在点菜页要被高频读取
/// （每次切分类都要列表），每次都解析 JSON 是浪费；而改菜单是低频操作，
/// 改完立刻原子写回文件即可。
/// </para>
/// <para>
/// 写文件的异常<b>不吞</b>：菜单没写进去却让界面显示"已保存"，是最坏的一种体验 ——
/// 店主下次打开发现改动没了，还以为是程序丢数据。
/// </para>
/// </remarks>
public sealed class MenuCatalog
{
    private readonly Func<DateTime> _now;
    private MenuDocument _document;

    private MenuCatalog(MenuDocument document, Func<DateTime>? now)
    {
        _document = document;
        _now = now ?? (() => AppTime.Now);
    }

    /// <summary>分类（已按 sortNo 排好，只含文件里的全部）</summary>
    public IReadOnlyList<CategoryRow> Categories => _document.Categories;

    /// <summary>菜品（已按 sortNo 排好）</summary>
    public IReadOnlyList<DishRow> Dishes => _document.Dishes;

    /// <summary>菜单文件的实际路径（界面上要显示出来）</summary>
    public static string FilePath => MenuFile.Path;

    /// <summary>
    /// 载入菜单：有文件读文件，没文件从库导出一次再落盘。
    /// </summary>
    /// <param name="exporter">从数据库导出的委托（没有库时传 null，用空菜单）</param>
    /// <param name="now">取当前时间的委托（测试可注入固定时钟，备份文件名才不会跳）</param>
    public static MenuCatalog Load(Func<MenuDocument>? exporter, Func<DateTime>? now = null)
    {
        var raw = ConfigFiles.Read(MenuFile.Path);

        if (raw is not null)
        {
            // 文件在就**以文件为准**；解析失败会抛 DomainValidationException，
            // 由启动流程决定怎么提示（宁可报错，也不要静默退回数据库，
            // 否则店主改了文件却不生效，根本查不出来）
            return new MenuCatalog(MenuFile.Parse(raw), now);
        }

        var document = exporter?.Invoke()
            ?? new MenuDocument(MenuDocument.CurrentFormat, [], []);

        var catalog = new MenuCatalog(document, now);
        catalog.Save();

        return catalog;
    }

    /// <summary>整份替换（导入用）：先校验再落盘</summary>
    public void Replace(MenuDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        // 走一遍校验：导入的文件也必须是合法菜单
        var validated = MenuFile.Parse(MenuFile.Serialize(document));

        _document = validated;
        Save();
    }

    /// <summary>写回文件（原子写 + 留备份）</summary>
    public void Save() =>
        MenuFile.Save(_document, _now().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using YuPos.Domain;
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
/// <b>目录是实例自己的</b>：不再有进程级静态覆盖 —— 生产的启动装配与每个测试
/// 各自持有自己的目录，并行跑也互不影响。
/// </para>
/// <para>
/// <b>写文件的异常不吞</b>：菜单没写进去却让界面显示"已保存"，是最坏的一种体验 ——
/// 店主下次打开发现改动没了，还以为是程序丢数据。所以 <see cref="Mutate"/> 的顺序是
/// 先校验 → 再落盘 → 成功后内存才换新；任何一步失败，内存与磁盘都还是原样。
/// </para>
/// </remarks>
public sealed class MenuCatalog
{
    private readonly string _directory;
    private readonly Func<DateTime> _now;
    private MenuDocument _document;

    private MenuCatalog(string directory, MenuDocument document, Func<DateTime>? now)
    {
        _directory = directory;
        _document = document;
        _now = now ?? (() => AppTime.Now);
    }

    /// <summary>菜单文件所在的目录</summary>
    public string ConfigDirectory => _directory;

    /// <summary>菜单文件的实际路径（界面上要显示出来）</summary>
    public string Path => MenuFile.PathIn(_directory);

    /// <summary>文件格式版本</summary>
    public int Format => _document.Format;

    /// <summary>分类（文件里的全部，未排序；排序由调用方决定）</summary>
    public IReadOnlyList<CategoryRow> Categories => _document.Categories;

    /// <summary>菜品（文件里的全部）</summary>
    public IReadOnlyList<DishRow> Dishes => _document.Dishes;

    /// <summary>分类 → 出品口绑定（跟着菜单走：哪类菜从哪个口出）</summary>
    public IReadOnlyList<CategoryPrinterRow> CategoryPrinters => _document.Bindings;

    /// <summary>当前文档的快照（导入导出用）</summary>
    public MenuDocument Snapshot() => _document;

    /// <summary>
    /// 载入菜单：有文件读文件，没文件从库导出一次再落盘。
    /// </summary>
    /// <param name="directory">配置文件目录（生产用程序目录，测试用临时目录）</param>
    /// <param name="exporter">从数据库导出的委托（没有库时传 null，用空菜单）</param>
    /// <param name="now">取当前时间的委托（测试可注入固定时钟，备份文件名才不会跳）</param>
    /// <param name="warn">非致命告警回调（例如"已回退到备份"）</param>
    public static MenuCatalog Load(
        string directory,
        Func<MenuDocument>? exporter = null,
        Func<DateTime>? now = null,
        Action<string>? warn = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var path = MenuFile.PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var document = exporter?.Invoke() ?? MenuDocument.Empty;

            var created = new MenuCatalog(directory, document, now);
            created.Save();

            return created;
        }

        try
        {
            return new MenuCatalog(directory, MenuFile.Parse(raw, path), now);
        }
        catch (DomainValidationException ex)
        {
            // 文件坏了不能就此让店铺开不了门：先回退最近一份备份，
            // 并把"你改坏了"这件事明确告诉店主（告警进启动告警区）。
            var backup = ConfigFiles.LatestBackup(path);

            if (backup is not null)
            {
                var backupRaw = ConfigFiles.Read(backup);

                if (backupRaw is not null && TryParse(backupRaw, backup, out var recovered))
                {
                    warn?.Invoke($"菜单文件读不出来（{ex.Message}），已回退到备份：{backup}");

                    return new MenuCatalog(directory, recovered, now);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// 改菜单：校验 → 落盘 → 成功后内存才更新。
    /// </summary>
    /// <param name="change">基于当前文档算出新文档（可以在这里做业务校验并抛异常）</param>
    /// <exception cref="DomainValidationException">校验不通过，或新文档不合法</exception>
    public void Mutate(Func<MenuDocument, MenuDocument> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        var next = change(_document)
            ?? throw new DomainValidationException("菜单变更没有产生新内容");

        var serialized = MenuFile.Serialize(next);

        // 什么都没变就别写：换分类顺序已经到头、把菜移到原分类这类"到边界了"的操作，
        // 不该每次都往文件夹里堆一份 .bak
        if (string.Equals(serialized, MenuFile.Serialize(_document), StringComparison.Ordinal))
        {
            return;
        }

        // 走一遍完整校验：写出去的必须是能读回来的
        var validated = MenuFile.Parse(serialized, Path);

        MenuFile.Save(_directory, validated, Stamp());

        // 落盘成功之后才换内存：写失败时界面拿到的还是旧菜单，不会假报"已保存"
        _document = validated;
    }

    /// <summary>整份替换（导入用）：先校验再落盘</summary>
    public void Replace(MenuDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        Mutate(_ => document);
    }

    /// <summary>
    /// 重新从磁盘读（有人在记事本里改完保存了，不用重启程序）。
    /// </summary>
    /// <exception cref="DomainValidationException">文件不见了或内容不合法</exception>
    public void ReloadFromDisk()
    {
        var path = Path;
        var raw = ConfigFiles.Read(path)
            ?? throw new DomainValidationException($"菜单文件不在了：{path}");

        _document = MenuFile.Parse(raw, path);
    }

    /// <summary>把当前内存里的菜单写回文件（原子写 + 留备份）</summary>
    public void Save() => MenuFile.Save(_directory, _document, Stamp());

    /// <summary>下一个分类 id（文件内自增，与数据库无关）</summary>
    public long NextCategoryId() =>
        _document.Categories.Count == 0 ? 1 : _document.Categories.Max(c => c.Id) + 1;

    /// <summary>下一个菜品 id（文件内自增，与数据库无关）</summary>
    public long NextDishId() =>
        _document.Dishes.Count == 0 ? 1 : _document.Dishes.Max(d => d.Id) + 1;

    /// <summary>把"元"文本读成分（文件已校验过，读不出来说明内存被绕过改了）</summary>
    internal static long Cents(string priceYuan) =>
        Money.TryParseYuan(priceYuan, out var cents)
            ? cents
            : throw new DomainValidationException($"价格「{priceYuan}」看不懂");

    private static bool TryParse(string raw, string path, [NotNullWhen(true)] out MenuDocument? document)
    {
        try
        {
            document = MenuFile.Parse(raw, path);
            return true;
        }
        catch (DomainValidationException)
        {
            document = null;
            return false;
        }
    }

    private string Stamp() =>
        _now().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
}

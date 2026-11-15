using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using YuPos.Domain;
using YuPos.Domain.Runtime;

namespace YuPos.Data.Files;

/// <summary>
/// 其余配置的进程内真相：从 <c>app-config.json</c> 读进来，改完再写回去。
/// </summary>
/// <remarks>
/// <para>
/// <b>与 <see cref="MenuCatalog"/> 同构</b>：菜单一个文件（天天改价），其余配置一个文件
/// （开业配好很少动）。数据库只放订单 —— 桌台、操作员、打印机不再进库。
/// </para>
/// <para>
/// <b>目录是实例自己的</b>：生产的启动装配与每个测试各自持有自己的目录，并行跑互不影响。
/// </para>
/// <para>
/// <b>写文件的异常不吞</b>：顺序是 校验 → 落盘 → 成功后内存才换新。
/// 没写进去却让界面显示"已保存"，是最坏的一种体验。
/// </para>
/// <para>
/// <b>settings 段</b>：这一段现在仍以老配置文件（<c>app.config.json</c>）为准，
/// 所以每次落盘前把<b>当前生效的设置</b>填进去 —— 文件里这一段永远是真实值，
/// 不会出现"文件写着 A、程序跑着 B"。等老配置文件合并进来之后，这一段才反过来变成权威。
/// </para>
/// </remarks>
public sealed class AppConfigStore
{
    private readonly string _directory;
    private readonly Func<DateTime> _now;
    private readonly Func<AppSettings>? _liveSettings;
    private AppConfigDocument _document;

    private AppConfigStore(
        string directory,
        AppConfigDocument document,
        Func<DateTime>? now,
        Func<AppSettings>? liveSettings)
    {
        _directory = directory;
        _document = document;
        _now = now ?? (() => AppTime.Now);
        _liveSettings = liveSettings;
    }

    /// <summary>配置文件所在的目录</summary>
    public string ConfigDirectory => _directory;

    /// <summary>配置文件的实际路径（界面上要显示出来）</summary>
    public string Path => AppConfigFile.PathIn(_directory);

    /// <summary>桌台（文件里的全部，未排序）</summary>
    public IReadOnlyList<TableRow> Tables => _document.Tables;

    /// <summary>操作员（文件里的全部）</summary>
    public IReadOnlyList<OperatorRow> Operators => _document.Operators;

    /// <summary>打印机（文件里的全部）</summary>
    public IReadOnlyList<PrinterRow> Printers => _document.Printers;

    /// <summary>店内设置（文件里的那一份）</summary>
    public AppSettings Settings => _document.Settings;

    /// <summary>当前文档的快照（导入导出用）</summary>
    public AppConfigDocument Snapshot() => _document;

    /// <summary>
    /// 载入配置：有文件读文件，没文件导出一次再落盘。
    /// </summary>
    /// <param name="directory">配置文件目录（生产用程序目录，测试用临时目录）</param>
    /// <param name="exporter">导出委托（通常是从数据库搬存量）；为 null 时用默认值</param>
    /// <param name="now">取当前时间的委托（测试可注入固定时钟）</param>
    /// <param name="warn">非致命告警回调（例如"已回退到备份"）</param>
    /// <param name="liveSettings">当前生效的设置（每次落盘前会填进 settings 段）</param>
    public static AppConfigStore Load(
        string directory,
        Func<AppConfigDocument>? exporter = null,
        Func<DateTime>? now = null,
        Action<string>? warn = null,
        Func<AppSettings>? liveSettings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var path = AppConfigFile.PathIn(directory);
        var raw = ConfigFiles.Read(path);

        if (raw is null)
        {
            var document = exporter?.Invoke() ?? AppConfigFile.DefaultDocument();
            var created = new AppConfigStore(directory, document, now, liveSettings);
            created.Save();

            return created;
        }

        try
        {
            return new AppConfigStore(directory, AppConfigFile.Parse(raw, path), now, liveSettings);
        }
        catch (DomainValidationException ex)
        {
            // 配置文件坏了不能就此让店铺开不了门：先回退最近一份备份，并明确告知
            var backup = ConfigFiles.LatestBackup(path);

            if (backup is not null)
            {
                var backupRaw = ConfigFiles.Read(backup);

                if (backupRaw is not null && TryParse(backupRaw, backup, out var recovered))
                {
                    warn?.Invoke($"配置文件读不出来（{ex.Message}），已回退到备份：{backup}");

                    return new AppConfigStore(directory, recovered, now, liveSettings);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// 改配置：校验 → 落盘 → 成功后内存才更新。
    /// </summary>
    /// <param name="change">基于当前文档算出新文档（可以在这里做业务校验并抛异常）</param>
    /// <exception cref="DomainValidationException">校验不通过，或新文档不合法</exception>
    public void Mutate(Func<AppConfigDocument, AppConfigDocument> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        var next = change(_document)
            ?? throw new DomainValidationException("配置变更没有产生新内容");

        next = WithLiveSettings(next);

        var serialized = AppConfigFile.Serialize(next);

        if (string.Equals(serialized, AppConfigFile.Serialize(_document), StringComparison.Ordinal))
        {
            return;
        }

        var validated = AppConfigFile.Parse(serialized, Path);

        AppConfigFile.Save(_directory, validated, Stamp());

        // 落盘成功之后才换内存：写失败时界面拿到的还是旧配置
        _document = validated;
    }

    /// <summary>整份替换（导入用）：先校验再落盘</summary>
    public void Replace(AppConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        Mutate(_ => document);
    }

    /// <summary>重新从磁盘读（有人在记事本里改完保存了，不用重启程序）</summary>
    /// <exception cref="DomainValidationException">文件不见了或内容不合法</exception>
    public void ReloadFromDisk()
    {
        var path = Path;
        var raw = ConfigFiles.Read(path)
            ?? throw new DomainValidationException($"配置文件不在了：{path}");

        _document = AppConfigFile.Parse(raw, path);
    }

    /// <summary>把当前内存里的配置写回文件（原子写 + 留备份）</summary>
    public void Save() => AppConfigFile.Save(_directory, WithLiveSettings(_document), Stamp());

    /// <summary>下一个桌台 id（文件内自增，与数据库无关）</summary>
    public long NextTableId() => NextId(_document.Tables.Select(t => t.Id));

    /// <summary>下一个操作员 id</summary>
    public long NextOperatorId() => NextId(_document.Operators.Select(o => o.Id));

    /// <summary>下一个打印机 id</summary>
    public long NextPrinterId() => NextId(_document.Printers.Select(p => p.Id));

    private static long NextId(IEnumerable<long> ids)
    {
        var list = ids.ToList();
        return list.Count == 0 ? 1 : list.Max() + 1;
    }

    /// <summary>把当前生效的设置填进 settings 段（文件里那一段必须是真值）</summary>
    private AppConfigDocument WithLiveSettings(AppConfigDocument document) =>
        _liveSettings is null ? document : document with { Settings = _liveSettings() };

    private static bool TryParse(string raw, string path, [NotNullWhen(true)] out AppConfigDocument? document)
    {
        try
        {
            document = AppConfigFile.Parse(raw, path);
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

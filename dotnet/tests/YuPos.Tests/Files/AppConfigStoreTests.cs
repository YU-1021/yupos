using YuPos.Data.Files;
using YuPos.Domain;
using YuPos.Domain.Runtime;

namespace YuPos.Tests.Files;

/// <summary>
/// 配置文件（<c>app-config.json</c>）的读写与校验。
///
/// <para>
/// <b>为什么单独测一遍"和菜单一样的机制"</b>：这两份文件是店主唯一的配置来源，
/// 坏文件的后果是"开不了门"。机制相同不代表性情相同 ——
/// 配置有桌台/操作员/打印机三段，每段的唯一性范围都不一样。
/// </para>
/// </summary>
public class AppConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"yupos-cfg-{Guid.NewGuid():N}");

    private static readonly DateTime BaseTime = new(2026, 11, 15, 10, 0, 0);

    private int _tick;

    public AppConfigStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    // ─────────────────────────── 载入与落盘 ───────────────────────────

    [Fact]
    public void 第一次载入用默认值并落盘()
    {
        var store = Load();

        Assert.True(File.Exists(store.Path));

        // 默认：大厅 12 桌 + 房间 4 间 + 一个收银员
        Assert.Equal(16, store.Tables.Count);
        Assert.Single(store.Operators);
        Assert.Equal("收银员", store.Operators[0].Name);
        Assert.Empty(store.Printers);
    }

    [Fact]
    public void 文件存在时以文件为准不再问数据库()
    {
        Load();

        var exporterCalled = false;
        var reloaded = LoadStore(exporter: () =>
        {
            exporterCalled = true;
            return AppConfigFile.DefaultDocument();
        });

        Assert.False(exporterCalled);
        Assert.Equal(16, reloaded.Tables.Count);
    }

    [Fact]
    public void 手改文件后重新载入就生效()
    {
        var store = Load();

        var text = File.ReadAllText(store.Path)
            .Replace("\"name\": \"1\"", "\"name\": \"外摆1\"", StringComparison.Ordinal);
        File.WriteAllText(store.Path, text);

        store.ReloadFromDisk();

        Assert.Contains(store.Tables, t => t.Name == "外摆1");
    }

    [Fact]
    public void 改配置会立刻写进文件并留下备份()
    {
        var store = Load();

        store.Mutate(document => document with
        {
            Tables = [.. document.Tables, new TableRow(99, "外摆1", "外摆", 1, true)]
        });

        Assert.Contains(
            AppConfigFile.Parse(File.ReadAllText(store.Path)).Tables,
            t => t.Name == "外摆1");

        Assert.NotNull(ConfigFiles.LatestBackup(store.Path));
    }

    [Fact]
    public void 文件改坏时回退到上一份备份并给出告警()
    {
        var store = Load();

        store.Mutate(document => document with
        {
            Tables = [.. document.Tables, new TableRow(99, "外摆1", "外摆", 1, true)]
        });

        File.WriteAllText(store.Path, "{ 手滑删了个逗号 ");

        var warnings = new List<string>();
        var recovered = LoadStore(warn: warnings.Add);

        // 备份里是"加桌之前"的状态
        Assert.Equal(16, recovered.Tables.Count);
        Assert.Single(warnings);
        Assert.Contains("回退", warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void 没有备份又改坏了就直接报错而不是悄悄用默认值()
    {
        var store = Load();
        File.WriteAllText(store.Path, "不是 JSON");

        var ex = Assert.Throws<DomainValidationException>(() => Load());

        Assert.Contains(store.Path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 写盘失败时内存与磁盘都保持原样()
    {
        var store = Load();
        var before = File.ReadAllText(store.Path);

        // 加一张没名字的桌 → 校验在写盘之前就拦下来
        Assert.Throws<DomainValidationException>(() => store.Mutate(document => document with
        {
            Tables = [.. document.Tables, new TableRow(99, "  ", "外摆", 1, true)]
        }));

        Assert.Equal(16, store.Tables.Count);
        Assert.Equal(before, File.ReadAllText(store.Path));
    }

    [Fact]
    public void 内容没变化就不写盘也不堆备份()
    {
        var store = Load();
        var before = File.ReadAllText(store.Path);

        store.Mutate(document => document);

        Assert.Null(ConfigFiles.LatestBackup(store.Path));
        Assert.Equal(before, File.ReadAllText(store.Path));
    }

    // ─────────────────────────── 校验 ───────────────────────────

    [Fact]
    public void 桌台重名要拦住()
    {
        var document = AppConfigFile.DefaultDocument() with
        {
            Tables =
            [
                new TableRow(1, "1", "大厅", 1, true),
                new TableRow(2, "1", "大厅", 2, true)
            ]
        };

        var ex = Assert.Throws<DomainValidationException>(() =>
            AppConfigFile.Parse(AppConfigFile.Serialize(document)));

        Assert.Contains("重复的桌台", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 桌台id撞号要拦住()
    {
        var document = AppConfigFile.DefaultDocument() with
        {
            Tables =
            [
                new TableRow(7, "1", "大厅", 1, true),
                new TableRow(7, "2", "大厅", 2, true)
            ]
        };

        var ex = Assert.Throws<DomainValidationException>(() =>
            AppConfigFile.Parse(AppConfigFile.Serialize(document)));

        Assert.Contains("id 重复", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 操作员重名要拦住()
    {
        var document = AppConfigFile.DefaultDocument() with
        {
            Operators =
            [
                new OperatorRow(1, "小王", null, "cashier", true),
                new OperatorRow(2, "小王", null, "cashier", true)
            ]
        };

        var ex = Assert.Throws<DomainValidationException>(() =>
            AppConfigFile.Parse(AppConfigFile.Serialize(document)));

        Assert.Contains("重复的操作员", ex.Message, StringComparison.Ordinal);
    }

    // ─────────────────────────── settings 段 ───────────────────────────

    [Fact]
    public void settings段永远是当前生效的设置()
    {
        var live = new AppSettings();
        live.App.ShopName = "阿强夜宵";

        var store = LoadStore(liveSettings: () => live);

        store.Mutate(document => document with
        {
            Tables = [.. document.Tables, new TableRow(99, "外摆1", "外摆", 1, true)]
        });

        var onDisk = AppConfigFile.Parse(File.ReadAllText(store.Path));

        Assert.Equal("阿强夜宵", onDisk.Settings.App.ShopName);
    }

    // ─────────────────────────── 辅助 ───────────────────────────

    /// <summary>载入配置；不传 exporter 时用默认值（等同于"库里没有存量"）</summary>
    private AppConfigStore LoadStore(
        Func<AppConfigDocument>? exporter = null,
        Action<string>? warn = null,
        Func<AppSettings>? liveSettings = null) =>
        AppConfigStore.Load(
            _dir,
            exporter,
            () => BaseTime.AddSeconds(_tick++),
            warn,
            liveSettings);

    private AppConfigStore Load(Action<string>? warn = null) => LoadStore(warn: warn);
}

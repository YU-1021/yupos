using System.IO;
using Microsoft.Data.Sqlite;
using YuPos.Application.Menu;
using YuPos.Application.Orders;
using YuPos.Application.Payments;
using YuPos.Application.Printing;
using YuPos.Application.Settings;
using YuPos.Application.Tables;
using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Data.Settings;
using YuPos.Data.Sqlite;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;

namespace YuPos.App.Services;

/// <summary>
/// 应用装配：把设置、数据库、仓储、打印、会话接到一起。
///
/// <para>
/// 全应用只有**一个**这样的实例，在启动时建好、退出时释放。
/// 这样"数据库连的是哪个文件""当前是什么模式""打印走真机还是模拟"
/// 都只有一处答案，不会出现两个页面各连一个库的情况。
/// </para>
///
/// <para>
/// <b>数据库路径与旧版完全一致</b>：<c>%APPDATA%\yupos\data\yupos.db</c>。
/// 新旧两版指的是同一个文件，所以可以并行运行、也才能做双轨比对。
/// </para>
///
/// <para>
/// <b>启动失败不吞异常</b>：数据库打不开就让调用方看到原因（界面会弹出来），
/// 而不是"静默用内存库跑起来、单据全丢了"。
/// </para>
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly List<string> _bootWarnings = [];
    private readonly IMicropayChannel _payChannel;
    private bool _disposed;

    private AppServices(AppSettings settings, SqliteConnection connection, string configDirectory)
    {
        Settings = settings;
        Connection = connection;
        Repositories = new Repositories(connection);
        ConfigDirectory = configDirectory;

        // 菜单的唯一真相在 menu.json：文件不在就先从库里导出一次（把存量接过来），
        // 之后文件说了算。解析失败会回退最近一份备份并记一条启动告警。
        Menu = MenuCatalog.Load(
            configDirectory,
            exporter: () => MenuFile.FromDatabase(connection),
            warn: warning => _bootWarnings.Add(warning));

        MenuAdmin = new MenuService(Menu, Repositories);

        // 其余配置（桌台 / 操作员 / 打印机）也在文件里。
        // settings 段仍以老配置文件为准，所以落盘时把当前生效的设置填进去。
        Config = AppConfigStore.Load(
            configDirectory,
            exporter: () => AppConfigFile.FromDatabase(connection, Settings),
            warn: warning => _bootWarnings.Add(warning),
            liveSettings: () => Settings);

        Tables = new TableService(Repositories, Config);

        OutputDir = OutputPaths.Resolve(settings.App.OutputDir);

        // 送达确认的开关从设置里读（每次投递现读，改配置后不用重启）
        Printer = new PrintDispatcher(
            () => AppMode.Derive(Settings.App.Mode),
            settings.Printer.SimulateDir,
            () => new PrintVerifyOptions(
                Settings.Printer.VerifyDelivery,
                Settings.Printer.VerifyTimeoutMs));

        Session = new SessionService(Config, settings);
        SettingsAdmin = new SettingsService(Repositories, Config);
        // 营业日切点走委托：设置改了立刻生效，不用重启
        Orders = new OrderService(Repositories, bizDayCutHour: () => Settings.App.BizDayCutHour);

        // 对账与告警：先建它们，再把告警中心接成打印/收款的关键步骤上报口。
        // 顺序在这里很重要 —— 上报口必须在服务构造时就位，否则第一批失败没人知道。
        Reconciliation = new ReconciliationService(Repositories);

        Alerts = new AlertCenter(
            Reconciliation,
            () => Printing is null ? [] : Printing.PendingReprints());

        Printing = new PrintService(
            Repositories,
            Orders,
            Printer,
            settings,
            Menu,
            Config,
            sink: Alerts.Raise);

        PrintQueue = new PrintQueueService(Repositories, Printing);

        // 微信付款码收款：按配置装配通道。
        // 没配好时给一个"明确说自己没配"的通道，而不是让收银页在点下去的一瞬间抛异常 ——
        // 那会弹"程序出错了"，而真实情况只是还没填商户号。
        _payChannel = BuildPayChannel(settings.Pay.WxPay, configDirectory, out var payProblem);
        WeChatPayProblem = payProblem;

        Payments = new PaymentService(
            Repositories,
            Orders,
            _payChannel,
            sink: Alerts.Raise,
            // 微信账单上的商品描述用店主自己填的店名（设置里改，改了下次收款就生效）
            shopName: () => Settings.App.ShopName);
    }

    /// <summary>应用设置（与旧版共用 app.config.json）</summary>
    public AppSettings Settings { get; }

    /// <summary>配置文件目录（menu.json / app-config.json 就在这里）</summary>
    public string ConfigDirectory { get; }

    /// <summary>菜单的进程内真相（从 menu.json 载入）</summary>
    public MenuCatalog Menu { get; }

    /// <summary>菜单维护（读写 menu.json 并即时落盘）</summary>
    public MenuService MenuAdmin { get; }

    /// <summary>其余配置的进程内真相（桌台 / 操作员 / 打印机，来自 app-config.json）</summary>
    public AppConfigStore Config { get; }

    /// <summary>桌台（读写 app-config.json 并即时落盘）</summary>
    public TableService Tables { get; }

    /// <summary>系统设置（操作员在 app-config.json 里，店铺设置仍在老配置文件）</summary>
    public SettingsService SettingsAdmin { get; }

    /// <summary>数据库连接（WAL、外键开、busy_timeout=5000）</summary>
    public SqliteConnection Connection { get; }

    /// <summary>仓储集合</summary>
    public Repositories Repositories { get; }

    /// <summary>打印投递（按模式决定送真机还是写模拟文件）</summary>
    public PrintDispatcher Printer { get; }

    /// <summary>当前会话（操作员）</summary>
    public SessionService Session { get; }

    /// <summary>订单编排（开单 / 加菜 / 退菜 / 出单 / 结算）</summary>
    public OrderService Orders { get; }

    /// <summary>打印编排（出单到厨房 / 顾客小票 / 出菜单 / 补打）</summary>
    public PrintService Printing { get; }

    /// <summary>打印队列（查看与治理厨房工单：重打 / 作废 / 清理历史）</summary>
    public PrintQueueService PrintQueue { get; }

    /// <summary>付款码收款编排（下单 → 查单 → 撤销 → 再查）</summary>
    public PaymentService Payments { get; }

    /// <summary>
    /// 微信收款现在能不能用；不能用时这里写清原因（空串 = 可用）。
    /// </summary>
    /// <remarks>
    /// 收银页据此禁用「扫码收款」并显示原因。**不能等到点了才报错** ——
    /// 收银员在忙的时候按一下没反应，只会再按一次，然后开始怀疑扫码枪坏了。
    /// </remarks>
    public string WeChatPayProblem { get; }

    /// <summary>微信收款是否可用</summary>
    public bool WeChatPayReady => WeChatPayProblem.Length == 0;

    /// <summary>对账（收款结果不明 / 账实不符 / 挂单过夜）</summary>
    public ReconciliationService Reconciliation { get; }

    /// <summary>告警中心：把关键步骤的失败攒到顶栏红条上</summary>
    public AlertCenter Alerts { get; }

    /// <summary>统一输出目录（诊断 / 备份 / 模拟小票）</summary>
    public string OutputDir { get; }

    /// <summary>启动过程中的非致命告警（配置损坏、默认值回退等），界面上可查</summary>
    public IReadOnlyList<string> BootWarnings => _bootWarnings;

    /// <summary>店铺设置保存后触发（顶栏的模式/店名、自检面板的路径都跟着变）</summary>
    public event Action? SettingsChanged;

    /// <summary>
    /// 通知"设置变了"。
    /// </summary>
    /// <remarks>
    /// <b>为什么要这个</b>：模式（生产/模拟）是这套系统唯一的安全开关，而顶栏那行字
    /// 原来只在切页/登录变化时刷新 —— 把模拟改成生产并保存后，顶栏还写着
    /// "模拟模式（不会真实扣款与打印）"，颜色还是红的。人会以为没生效、再保存一次，
    /// 或者干脆按"反正是模拟"去操作一台真打印机。
    /// </remarks>
    public void NotifySettingsChanged() => SettingsChanged?.Invoke();

    /// <summary>当前模式派生结果</summary>
    public ModeEffects Effects() => AppMode.Derive(Settings.App.Mode);

    /// <summary>是否模拟模式（顶栏徽标用）</summary>
    public bool IsSimulating => Effects().PrinterSimulate || Effects().WxPayMock;

    /// <summary>
    /// 数据库文件路径。
    /// </summary>
    /// <remarks>
    /// 可用环境变量 <c>YUPOS_DB_FILE</c> 覆盖，用于：
    /// ① 拿现场库的**副本**做验证（不碰原件，也不影响正在营业的旧版）；
    /// ② P9 的双轨比对（新旧两版各连一个库，跑同样操作后比对结果）；
    /// ③ 验收演练（在副本上试升级、试回滚）。
    /// 没有这个开关时，任何试验都只能用真库，风险太高。
    /// </remarks>
    public static string DatabaseFile
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("YUPOS_DB_FILE");
            return string.IsNullOrWhiteSpace(overridden)
                ? Path.Combine(SettingsStore.ConfigDirectory, "data", "yupos.db")
                : Path.GetFullPath(overridden.Trim());
        }
    }

    /// <summary>
    /// 启动装配。
    /// </summary>
    /// <param name="dbFile">数据库文件；为空则用默认路径（测试可传临时文件）</param>
    /// <param name="log">启动日志回调</param>
    /// <param name="configDirectory">配置文件目录；为空则用默认解析（程序目录优先，不可写回退 %APPDATA%）</param>
    /// <exception cref="InvalidOperationException">数据库打不开或迁移失败</exception>
    public static AppServices Create(
        string? dbFile = null,
        Action<string>? log = null,
        string? configDirectory = null)
    {
        // 热敏打印机的中文编码要先注册；晚了会抛 NotSupportedException
        Gb18030.EnsureRegistered();

        var warnings = new List<string>();

        // 配置目录要先定下来：设置本身也在这个目录的 app-config.json 里（v3 起与菜单同一个文件）
        var configDir = string.IsNullOrWhiteSpace(configDirectory) ? ConfigFiles.Directory() : configDirectory;
        Directory.CreateDirectory(configDir);

        // 证书目录与一份"放哪几个文件"的说明：没有商户号的人看到它就明白该干什么
        WxPayCertificates.EnsureFolder(configDir);

        var settings = SettingsStore.LoadFrom(configDir, w =>
        {
            warnings.Add(w);
            log?.Invoke(w);
        });

        var file = string.IsNullOrWhiteSpace(dbFile) ? DatabaseFile : dbFile;
        var directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SqliteConnection? connection = null;
        try
        {
            connection = SqliteDatabaseFactory.OpenReadWrite(file);

            // v3 会删掉 category/dish/operator/printer/dining_table：
            // 升级前必须先把库里的存量导成文件，否则店主的菜单与桌台就没了。
            ExportLegacyConfigIfNeeded(connection, settings, configDir, log);

            var result = DatabaseMigrator.Migrate(connection, log);

            log?.Invoke(result.From == result.To
                ? $"数据库结构已是最新 v{result.To}"
                : $"数据库结构已从 v{result.From} 升级到 v{result.To}");

            // 配置类数据（桌台/操作员/打印机/菜单）不再进数据库：
            // 空库时由文件层的 DefaultDocument() 给出默认值，这里不需要种数据。

            var services = new AppServices(settings, connection, configDir);

            services._bootWarnings.AddRange(warnings);
            return services;
        }
        catch
        {
            // 装配失败必须把连接关掉，否则 WAL 文件会被占住，重试也打不开
            connection?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 按配置装配付款码通道。
    /// </summary>
    /// <param name="wx">配置里的微信段</param>
    /// <param name="configDirectory">配置目录（证书在它下面的 <c>cert/</c>）</param>
    /// <param name="problem">不可用的原因；可用时为空串</param>
    /// <remarks>
    /// 三种情况，行为必须区分清楚：
    /// <list type="number">
    ///   <item><b>模拟模式</b>（<c>wx.Mock</c>，由运行模式派生）：用 Mock 通道，
    ///     按付款码尾号编出成功/待支付/余额不足，<b>绝不真扣款</b>。</item>
    ///   <item><b>生产模式且配置齐全</b>：真通道。</item>
    ///   <item><b>生产模式但没配</b>：给一个"明确说没配"的通道 + 一句人话原因，
    ///     让收银页把按钮禁用并说明白。</item>
    /// </list>
    /// <b>顺序不能反</b>：先看 Mock 再看 Enabled。模拟模式下即使没勾"启用微信收款"，
    /// 演练也需要能走通流程；而生产模式没勾就是没启用。
    /// </remarks>
    private static IMicropayChannel BuildPayChannel(
        AppSettings.WxPaySection wx,
        string configDirectory,
        out string problem)
    {
        if (wx.Mock)
        {
            problem = string.Empty;
            return new MockMicropayChannel();
        }

        if (!wx.Enabled)
        {
            problem = "微信收款没有启用（设置 → 微信支付 → 勾选「启用微信收款」）";
            return new UnconfiguredMicropayChannel(problem);
        }

        var options = WxPayV3Options.TryCreate(wx, configDirectory, out var why);

        if (options is null)
        {
            problem = $"微信收款还用不了：{why}";
            return new UnconfiguredMicropayChannel(problem);
        }

        problem = string.Empty;
        return new WxPayV3Channel(options);
    }

    /// <summary>
    /// 升级前把库里存量的菜单 / 桌台 / 操作员 / 打印机导成文件。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么必须在迁移之前</b>：v3 会删掉那 7 张配置表。先迁移再导出的话，
    /// 店主的 11 个菜和 16 张桌就只剩一份示例数据了 —— 那是丢数据，不是升级。
    /// </para>
    /// <para>
    /// <b>文件已经存在就不动</b>：说明上一版已经把存量接过去了，
    /// 这时的文件才是最新真相，不能被库里的旧行盖掉。
    /// </para>
    /// </remarks>
    private static void ExportLegacyConfigIfNeeded(
        SqliteConnection connection,
        AppSettings settings,
        string configDirectory,
        Action<string>? log)
    {
        var menuPath = MenuFile.PathIn(configDirectory);
        var configPath = AppConfigFile.PathIn(configDirectory);

        if (File.Exists(menuPath) && File.Exists(configPath))
        {
            return;
        }

        if (!TableExists(connection, "dish") && !TableExists(connection, "dining_table"))
        {
            // 已经是 v3 之后的库：没有存量可导，靠默认值起步
            return;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);

        try
        {
            if (!File.Exists(menuPath))
            {
                MenuFile.Save(configDirectory, MenuFile.FromDatabase(connection), stamp);
                log?.Invoke($"已把库里的菜单导出到 {menuPath}");
            }

            if (!File.Exists(configPath))
            {
                AppConfigFile.Save(configDirectory, AppConfigFile.FromDatabase(connection, settings), stamp);
                log?.Invoke($"已把库里的桌台/操作员/打印机导出到 {configPath}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // 导不出来就别升级：宁可这次不开门，也不要删掉店主已有的菜单
            throw new InvalidOperationException(
                $"升级前把配置导出到文件失败，已中止（数据库没有改动）：{ex.Message}", ex);
        }
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        command.Parameters.AddWithValue("$name", table);

        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// 清空订单（开发/测试用）。
    /// </summary>
    /// <remarks>
    /// 只删订单与它的关联记录（明细、支付流水、打印日志、厨房工单），
    /// <b>不动菜单、桌台、操作员</b> —— 所以比 <c>--reset-db</c> 温和得多：
    /// 反复测试点单/收款/打印时不必重新录一遍菜单。
    /// <para>
    /// <b>默认只删未结账/已作废的单</b>：已收款的账目留着（连流水一起）。
    /// 顺手点一下就把营业额删掉、把单号归零，是这套系统里最贵的误操作。
    /// </para>
    /// </remarks>
    public PurgeOrdersResult ClearAllOrders(bool includeSettled = false) =>
        Orders.DeleteAllOrders(includeSettled);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // 通道里握着 HttpClient：不释放会留下连接池与句柄
        if (_payChannel is IDisposable disposable)
        {
            disposable.Dispose();
        }

        // 先关连接再清池：连接池会一直占着文件句柄
        Connection.Dispose();
        SqliteConnection.ClearAllPools();
    }
}
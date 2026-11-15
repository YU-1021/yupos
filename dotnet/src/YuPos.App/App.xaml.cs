using System.IO;
using System.Windows.Threading;
// 统一走 HandyControl 的弹窗：外观与其余界面一致（圆角、字体、按钮层级），
// 而且它把按钮顺序与默认焦点也统一了 —— 原生 MessageBox 在不同 Windows 版本上
// 按钮顺序与样式都不一样，收银员容易点错。
using MessageBox = HandyControl.Controls.MessageBox;
using YuPos.App.Diagnostics;
using System.Windows;
using YuPos.App.Services;
using YuPos.Hardware.Printing;

namespace YuPos.App;

/// <summary>
/// 应用入口。
///
/// <para>
/// <b>刻意不用 <c>StartupUri</c></b>：那样窗口会在 <c>OnStartup</c> 之前就被创建，
/// 而装配（打开数据库、跑迁移）必须在窗口出来之前完成 ——
/// 否则窗口先闪出来、再因为数据库打不开而崩，用户看到的是"闪退"，不是原因。
/// </para>
///
/// <para>
/// 所以这里显式按顺序做：装配 → 成功则开窗口 / 失败则弹明确原因后退出。
/// 收银机上"打不开"必须一眼看出为什么，不能让人对着黑屏猜。
/// </para>
/// </summary>
public partial class App : System.Windows.Application
{
    private AppServices? _services;

    /// <summary>单实例锁（进程活着就持有；退出时释放）</summary>
    private Diagnostics.SingleInstance? _instance;

    /// <summary>界面线程连续出错的次数（用来判断"是不是该让人重启"）</summary>
    private int _uiExceptionCount;

    private DateTime _windowStartAt;

    /// <summary>记一次界面异常，并按"最近一分钟内"的滑动窗口计数</summary>
    /// <remarks>
    /// 原来只在第一次异常时记时间、之后再没更新过，于是"连续出错建议重启"
    /// 只对启动后的第一分钟有效 —— 收银机连开几天时，那个判断永远不会再触发。
    /// </remarks>
    private void NoteUiException()
    {
        var now = DateTime.Now;

        if (_uiExceptionCount == 0 || now - _windowStartAt > ExceptionWindow)
        {
            _windowStartAt = now;
            _uiExceptionCount = 1;
            return;
        }

        _uiExceptionCount++;
    }

    /// <summary>"连续出错"的统计窗口</summary>
    private static readonly TimeSpan ExceptionWindow = TimeSpan.FromMinutes(1);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "启动守卫：装配阶段任何异常都意味着程序无法工作（数据库打不开、迁移失败、" +
                        "配置损坏）。这里必须兜住全部异常并弹出明确原因，而不是让进程静默退出 —— " +
                        "收银机上『打不开』必须一眼看出为什么。")]
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 调试开关：重建数据库（会先把现有库备份到统一输出目录）
        if (e.Args.Any(a => string.Equals(a, "--reset-db", StringComparison.OrdinalIgnoreCase)))
        {
            ResetDatabase();
            return;
        }

        // 调试开关：只清空订单，保留菜单/桌台/操作员
        if (e.Args.Any(a => string.Equals(a, "--reset-orders", StringComparison.OrdinalIgnoreCase)))
        {
            ResetOrders();
            return;
        }

        var log = new List<string>();

        // **先挂日志与兜底，再干别的**：装配阶段也可能炸（数据库、配置、打印机），
        // 那时更需要留下日志 —— 挂晚了就漏掉最该记的那一段。
        //
        // 日志挂在这里而不是 AppServices 里，是因为"日志写到哪儿"是**程序入口的决定**：
        // 放进服务容器的话，测试每建一次容器就会改掉全局日志目录，并行跑测试时互相踩。
        AppLog.Init();
        AttachCrashHandlers();

        // **单实例锁要早于一切数据库动作**（包括 --reset-db）：
        // 另一个实例正在收银时去重建数据库，是最坏的一种"帮忙"。
        _instance = Diagnostics.SingleInstance.Acquire(AppServices.DatabaseFile);

        if (!_instance.IsFirst)
        {
            AppLog.Warn("已有实例在运行，本次启动退出");

            ShowFatal(
                "收银程序已经在运行了。\n\n"
                + "同时开两个会让单号重复、两台界面各改各的，所以这里不让开第二个。\n\n"
                + "请切换到已经开着的那个窗口；如果找不到它，"
                + "先在任务栏里找一找，或重启电脑后再试。",
                "yupos 已经在运行",
                MessageBoxImage.Information);

            Shutdown(0);
            return;
        }

        // 调试开关：重建数据库（会先把现有库备份到统一输出目录）
        if (e.Args.Any(a => string.Equals(a, "--reset-db", StringComparison.OrdinalIgnoreCase)))
        {
            ResetDatabase();
            return;
        }

        // 调试开关：只清空订单，保留菜单/桌台/操作员
        if (e.Args.Any(a => string.Equals(a, "--reset-orders", StringComparison.OrdinalIgnoreCase)))
        {
            ResetOrders();
            return;
        }

        try
        {
            _services = AppServices.Create(log: log.Add);
        }
        catch (Exception ex)
        {
            // 装配失败：把原因说清楚再退出，不要崩在后台
            var detail = log.Count > 0 ? $"\n\n启动过程：\n  {string.Join("\n  ", log)}" : string.Empty;
            ShowFatal(
                $"启动失败，无法打开数据库。\n\n{ex.Message}{detail}\n\n" +
                $"数据库位置：\n{AppServices.DatabaseFile}\n\n" +
                "请确认该文件没有被其它程序占用，并检查磁盘空间。",
                "yupos 启动失败",
                MessageBoxImage.Error);

            Shutdown(1);
            return;
        }

        // 配置里可能把输出目录指到别处；装配完之后按实际生效的目录再指一次，
        // 保证日志与模拟打印、数据库备份落在同一个地方（出问题只让人找一个目录）。
        AppLog.Init(_services.Settings.App.OutputDir);
        AppLog.Info($"启动完成，数据库 {AppServices.DatabaseFile}，输出目录 {_services.OutputDir}");

        // **开机先备份**：收银机是"开一天用一天"，开机那一刻备一份，
        // 之后一整天的误操作都还有得救。同一天只备一次（见 DatabaseBackup 注释）。
        var outputDir = _services.Settings.App.OutputDir;

        if (DatabaseBackup.NeedsBackup(outputDir, DateTime.Now))
        {
            if (DatabaseBackup.Run(AppServices.DatabaseFile, outputDir, DateTime.Now) is null)
            {
                // 备份失败不拦启动（打不开收银是立刻的损失），但要留下痕迹，
                // 自检面板上会显示"今天没有备份成功"
                AppLog.Warn("开机自动备份失败，自检面板上会显示出来");
            }
        }
        else
        {
            AppLog.Info("今天已备份过，跳过");
        }

        var window = new MainWindow(_services);
        MainWindow = window;
        window.Show();

        // 调试开关：故意在界面线程抛一个异常，用来验证崩溃兜底真的在工作。
        // 兜底这种东西"写了"和"真的生效"是两件事；没有这个开关就只能靠等它出事。
        if (e.Args.Any(a => string.Equals(a, "--crash-test", StringComparison.OrdinalIgnoreCase)))
        {
            AppLog.Info("调试开关 --crash-test：3 秒后故意在界面线程抛异常，验证兜底");
            Dispatcher.BeginInvoke(
                () => throw new InvalidOperationException("这是一次故意的崩溃测试（--crash-test）"),
                DispatcherPriority.ApplicationIdle);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info("程序正常退出");
        _services?.Dispose();
        base.OnExit(e);
    }

    // ─────────────────────── 崩溃兜底 ───────────────────────

    /// <summary>
    /// 挂上三层异常兜底。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么三层都要</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><c>DispatcherUnhandledException</c> —— 界面线程的异常。
    ///     这是收银时最常遇到的一类（按钮回调里炸），<b>可以救活</b>。</item>
    ///   <item><c>AppDomain.UnhandledException</c> —— 非界面线程（打印、将来的支付轮询）。
    ///     这个救不回来，进程会退出，但至少能留下遗言。</item>
    ///   <item><c>TaskScheduler.UnobservedTaskException</c> —— 被丢掉的 Task 异常，
    ///     不处理的话会在 GC 时才变成"莫名其妙的崩溃"。</item>
    /// </list>
    /// <para>
    /// 用户报过一次崩溃（点切换操作员导致栈溢出），当时<b>什么痕迹都没留下</b>,
    /// 只能靠描述"点了什么就崩了"来猜。这三层就是不让那种事再发生。
    /// </para>
    /// </remarks>
    private void AttachCrashHandlers()
    {
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnTaskException;
    }

    /// <summary>
    /// 界面线程异常：记日志 + 告诉使用者 + <b>尽量继续跑</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 刻意 <c>Handled = true</c> 继续运行：收银机正收着钱，
    /// 因为一次界面异常整机关掉，比"少了一个按钮能点"严重得多。
    /// </para>
    /// <para>
    /// 但**连续出错就停下来**：同一个异常反复出现说明状态已经坏了，
    /// 继续跑只会产生更多错数据（而且会变成弹窗风暴）。
    /// 所以一分钟内第 3 次之后弹出"建议重启"的对话框。
    /// </para>
    /// </remarks>
    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        AppLog.Error(e.Exception, "界面线程");
        NoteUiException();
        AppLog.Info($"自愈：尝试重载当前页面（第 {_uiExceptionCount} 次）");

        var healed = MainWindow is MainWindow main && main.ReloadCurrentPage();

        if (_uiExceptionCount >= 3 && DateTime.Now - _windowStartAt <= ExceptionWindow)
        {
            ShowFatal(
                $"程序刚才连续出错 {_uiExceptionCount} 次，已写入日志。\n\n" +
                $"最后一次：{e.Exception.Message}\n\n" +
                $"日志：{AppLog.CurrentFile}\n\n" +
                "建议记下手上的单、重启程序再继续。",
                "yupos 出错了",
                MessageBoxImage.Warning);

            _uiExceptionCount = 0;
            return;
        }

        ShowFatal(
            $"刚才有一次操作出错了，已经记进日志。\n\n" +
            $"原因：{e.Exception.Message}\n\n" +
            (healed ? "界面已自动重载，可以继续用。\n\n" : string.Empty) +
            $"日志：{AppLog.CurrentFile}",
            "yupos 出错了",
            MessageBoxImage.Warning);
    }

    /// <summary>
    /// 启动阶段的致命提示：**用原生 MessageBox**，不用 HandyControl。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用到它的两处都在装配完成之前：单实例冲突、数据库打不开。
    /// </para>
    /// <para>
    /// <b>报错通道要依赖最少</b>：界面库在这一刻若因任何原因构造失败
    /// （主题包没找到、字体缺失、DPI 相关初始化异常），
    /// 表现就是"程序一声不响地退出"—— 比样式不统一糟糕得多。
    /// 先用全名调用绕开文件顶部的别名。
    /// </para>
    /// <para>
    /// 正常运行中的提示（<see cref="OnDispatcherException"/>）仍走 HandyControl：
    /// 那时界面已经起来了，样式统一更重要。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 弹一个"救命"对话框（**原生控件，不走 HandyControl**）。
    /// </summary>
    /// <remarks>
    /// 崩溃兜底本身可能在"资源/XAML 加载失败"时被调用 —— 那种时候再构造
    /// HandyControl 的弹窗会二次抛，直接落进"处理异常时又抛异常"的死循环。
    /// 自己再包一层 try：弹不出来就算了，日志已经写了。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "崩溃兜底里的兜底：弹窗失败不能再抛。")]
    private static void ShowFatal(string text, string title, MessageBoxImage icon)
    {
        try
        {
            System.Windows.MessageBox.Show(text, title, MessageBoxButton.OK, icon);
        }
        catch
        {
            // 见方法注释
        }
    }

    /// <summary>
    /// 非界面线程异常：进程保不住了，至少把遗言写下来。
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "崩溃兜底：这里再抛一次就什么也留不下了。")]
    private void OnDomainException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception ex)
            {
                AppLog.Error(ex, $"后台线程（即将退出：{e.IsTerminating}）");
            }
            else
            {
                AppLog.Error(new InvalidOperationException(e.ExceptionObject?.ToString() ?? "未知异常"), "后台线程");
            }
        }
        catch
        {
        }
    }

    /// <summary>被丢弃的 Task 异常：记下来，别让它在 GC 时变成莫名其妙的问题</summary>
    private void OnTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error(e.Exception, "未观察的 Task 异常");
        e.SetObserved();
    }

    /// <summary>
    /// 重建数据库：备份现有库 → 删除 → 退出。
    /// </summary>
    /// <remarks>
    /// <b>为什么要有这个开关</b>：结构还在频繁变动，每次都让人手动去
    /// <c>%APPDATA%</c> 里找文件删掉既麻烦又容易删错。
    /// 更重要的是：<b>它先备份再删</b> —— 调试期也难免想找回上一次的数据。
    /// 删除只针对<b>数据库文件</b>，不动配置、不动诊断目录。
    /// </remarks>
    /// <summary>
    /// 只清空订单（保留菜单、桌台、操作员），然后退出。
    /// </summary>
    /// <remarks>
    /// 比 <c>--reset-db</c> 温和：反复测试点单/收款/打印时不必重新录一遍菜单。
    /// 仍然要确认 —— "删掉所有单"不可撤销，顺手点掉代价太大。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "调试工具：任何失败都要原样告诉使用者，而不是让程序静默退出。")]
    private void ResetOrders()
    {
        try
        {
            using var services = AppServices.Create();

            var total = services.Repositories.Orders.All().Count;
            var pending = services.Orders.ListPending().Count;

            var answer = MessageBox.Show(
                $"将删除全部 {total} 张订单（其中未结账 {pending} 张），" +
                "以及它们的明细、支付流水、打印记录。\n\n" +
                "菜单、桌台、操作员不受影响；单号会从 0001 重新开始。\n\n" +
                "此操作不可撤销，确定继续？",
                "清空所有订单",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel);

            if (answer != MessageBoxResult.OK)
            {
                Shutdown(0);
                return;
            }

            var deleted = services.ClearAllOrders();

            MessageBox.Show(
                $"已删除 {deleted} 张订单。\n\n菜单、桌台、操作员保持不变。",
                "清空完成",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"清空订单失败：{ex.Message}",
                "yupos",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        Shutdown(0);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "重建数据库是调试工具，任何失败（权限、文件被占用、磁盘满）都要" +
                        "原样告诉使用者，而不是让程序静默退出。")]
    private void ResetDatabase()
    {
        var dbFile = AppServices.DatabaseFile;
        var backupDir = Path.Combine(
            OutputPaths.Resolve(),
            $"db-reset-{DateTime.Now:yyyyMMdd-HHmmss}");

        try
        {
            if (File.Exists(dbFile))
            {
                Directory.CreateDirectory(backupDir);
                foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
                {
                    var source = dbFile + suffix;
                    if (File.Exists(source))
                    {
                        File.Copy(source, Path.Combine(backupDir, Path.GetFileName(source)), overwrite: true);
                    }
                }

                foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
                {
                    var target = dbFile + suffix;
                    if (File.Exists(target))
                    {
                        File.Delete(target);
                    }
                }
            }

            MessageBox.Show(
                $"数据库已重建，下次启动会按最新结构新建。\n\n" +
                $"数据库：{dbFile}\n" +
                $"原库备份：{(Directory.Exists(backupDir) ? backupDir : "（原先没有数据库文件）")}",
                "yupos 重建数据库",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"重建数据库失败：{ex.Message}\n\n数据库：{dbFile}",
                "yupos 重建失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        Shutdown(0);
    }}
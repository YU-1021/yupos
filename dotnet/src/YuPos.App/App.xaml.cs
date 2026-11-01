using System.IO;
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

        try
        {
            _services = AppServices.Create(log: log.Add);
        }
        catch (Exception ex)
        {
            // 装配失败：把原因说清楚再退出，不要崩在后台
            var detail = log.Count > 0 ? $"\n\n启动过程：\n  {string.Join("\n  ", log)}" : string.Empty;
            MessageBox.Show(
                $"启动失败，无法打开数据库。\n\n{ex.Message}{detail}\n\n" +
                $"数据库位置：\n{AppServices.DatabaseFile}\n\n" +
                "请确认该文件没有被其它程序占用，并检查磁盘空间。",
                "yupos 启动失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(1);
            return;
        }

        var window = new MainWindow(_services);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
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
                MessageBoxImage.Warning);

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

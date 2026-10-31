using System.Windows;
using YuPos.App.Services;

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
}

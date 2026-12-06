using System.Windows;
using System.Windows.Threading;

namespace YuPos.App.Tests;

/// <summary>
/// WPF 测试宿主：一个专属的 STA 线程 + 一个 <see cref="Application"/>。
///
/// <para>
/// <b>为什么要这样</b>：WPF 有两条硬性约束，随手写测试一定会撞上：
/// </para>
/// <list type="number">
///   <item>控件必须在 <b>STA</b> 线程上创建（xUnit 的工作线程是 MTA）；</item>
///   <item><see cref="Application"/> 在<b>一个 AppDomain 里只能有一个</b>，
///     而且它的资源与创建它的 Dispatcher 绑定 ——
///     测试类并行跑时，两个线程同时 new 就会抛
///     「不能在同一 AppDomain 中创建多个 Application 实例」，
///     换个线程去读它的资源又会撞线程亲和性。</item>
/// </list>
///
/// <para>
/// 所以这里建**一个**常驻 STA 线程，装好 Application 与资源并跑起消息循环；
/// 所有界面相关的测试都通过 <see cref="Run"/> 派发到它上面执行。
/// 这样既满足约束，又不必让测试串行。
/// </para>
/// </summary>
internal static class WpfTestHost
{
    private static readonly Lazy<Dispatcher> Host = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>在 UI 线程上执行并把异常原样带回调用方</summary>
    public static void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Host.Value.CheckAccess())
        {
            action();
            return;
        }

        Host.Value.Invoke(action);
    }

    private static Dispatcher Start()
    {
        var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;

        var thread = new Thread(() =>
        {
            // 资源在 Application 建好后立刻合并，之后 Run 里就都能解析 StaticResource
            var app = new System.Windows.Application
            {
                // **必须显式关掉自动关闭**：默认的 OnLastWindowClose 会在
                // "某个测试创建的窗口被 Close()"时判定"最后一个窗口关了"，
                // 于是整个 Application 开始关闭；后面再加载任何 XAML 都会抛
                // 「应用程序对象正在关闭」。症状是**单独跑通过、全量跑偶发失败**
                //（取决于测试执行顺序）。这个坑真实踩过。
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            // **顺序必须与 App.xaml 完全一致**（HC 皮肤 → HC 模板 → 本项目主题）。
            // 测试环境与真机外观不一致时，LayoutHealthTests 断言的就不是真机布局，
            // 等于白测 —— 这类"测了个假对象"的问题比没测更糟。
            //
            // ‼️ 本程序集的 pack 名要**运行时取**，不能写死 "YuPos.App"：
            // 可执行文件已经改名叫 YuPOS（进程名），写死的那份 URI 会去
            // 加载一个不存在的程序集，整个测试主机直接崩掉
            // （症状是"只跑了七八个用例就中止"）。
            var appAssembly = typeof(YuPos.App.App).Assembly.GetName().Name;

            foreach (var source in new[]
                     {
                         "pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml",
                         "pack://application:,,,/HandyControl;component/Themes/Theme.xaml",
                         $"pack://application:,,,/{appAssembly};component/Themes/AppTheme.xaml"
                     })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri(source, UriKind.Absolute)
                });
            }

            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "yupos-wpf-test-host"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        ready.Wait();
        return dispatcher!;
    }
}

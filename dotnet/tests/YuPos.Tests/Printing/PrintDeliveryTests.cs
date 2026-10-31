using System.Text;
using YuPos.Domain.Runtime;
using YuPos.Hardware.Printing;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Tests.Printing;

/// <summary>
/// 模拟打印与投递分发。
///
/// <para>
/// <b>这组测试一律写临时目录</b>：旧版曾把模拟小票直接写到用户桌面，
/// 跑几次测试桌面就铺满了（用户实际反馈过）。这里的每个用例都传显式
/// <c>simulateDir</c>，绝不落到真实桌面。
/// </para>
/// </summary>
public class SimulatedPrintWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        $"yupos-simprint-{Guid.NewGuid():N}");

    public SimulatedPrintWriterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static SimulatedPrintRequest Request(
        string dir,
        string kind = "kitchen",
        string content = "厨 房 单\n小炒肉  ×2\n",
        byte[]? buffer = null,
        string printer = "厨房打印机",
        string? label = null) =>
        new(kind, label, printer, content, buffer ?? new EscPosBuilder(32).Text("小炒肉  ×2").Cut().Build(),
            PaperCols: 32, SimulateDir: dir);

    [Fact]
    public void 写出txt与bin两个文件()
    {
        var result = SimulatedPrintWriter.Write(Request(_dir), "2026-10-31 19:10:00");

        Assert.True(result.Printed);
        Assert.True(result.Simulated);
        Assert.NotNull(result.FilePath);
        Assert.NotNull(result.BinaryPath);
        Assert.True(File.Exists(result.FilePath));
        Assert.True(File.Exists(result.BinaryPath));
        Assert.Contains(_dir, result.FilePath!, StringComparison.Ordinal);
    }

    [Fact]
    public void 文件写到指定目录而不是桌面()
    {
        var result = SimulatedPrintWriter.Write(Request(_dir), "2026-10-31 19:10:00");

        var full = Path.GetFullPath(result.FilePath!);
        Assert.True(
            full.StartsWith(Path.GetFullPath(_dir), StringComparison.OrdinalIgnoreCase),
            $"文件应写在指定目录，实际: {full}$");
        Assert.DoesNotContain(OutputPaths.DesktopDirectory(), full, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void txt包含抬头实际内容与指令清单()
    {
        var result = SimulatedPrintWriter.Write(
            Request(_dir, content: "厨 房 单\n小炒肉  ×2\n"),
            "2026-10-31 19:10:00");

        var text = File.ReadAllText(result.FilePath!, Encoding.UTF8);

        Assert.Contains("yupos 模拟打印", text, StringComparison.Ordinal);
        Assert.Contains("单据类型 : kitchen", text, StringComparison.Ordinal);
        Assert.Contains("目标打印机: 厨房打印机", text, StringComparison.Ordinal);
        Assert.Contains("小炒肉  ×2", text, StringComparison.Ordinal);
        Assert.Contains("ESC/POS 指令清单", text, StringComparison.Ordinal);
        Assert.Contains("初始化打印机", text, StringComparison.Ordinal);
        Assert.Contains("切纸", text, StringComparison.Ordinal);
        Assert.Contains("GB18030", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 未配置打印机时在抬头里说明()
    {
        var result = SimulatedPrintWriter.Write(
            Request(_dir, printer: string.Empty),
            "2026-10-31 19:10:00");

        var text = File.ReadAllText(result.FilePath!, Encoding.UTF8);
        Assert.Contains("(未配置)", text, StringComparison.Ordinal);
        Assert.Contains("未配置真实打印机，仅模拟", text, StringComparison.Ordinal);
    }

    [Fact]
    public void bin字节与传入的字节完全一致()
    {
        var buffer = new EscPosBuilder(32).Text("中").Cut().Build();
        var result = SimulatedPrintWriter.Write(Request(_dir, buffer: buffer), "2026-10-31 19:10:00");

        Assert.Equal(buffer, File.ReadAllBytes(result.BinaryPath!));
    }

    [Fact]
    public void 没有字节时只写txt()
    {
        var result = SimulatedPrintWriter.Write(
            new SimulatedPrintRequest("test", null, "前台小票机", "纯文本内容", null, 32, _dir),
            "2026-10-31 19:10:00");

        Assert.True(File.Exists(result.FilePath));
        Assert.Null(result.BinaryPath);

        var text = File.ReadAllText(result.FilePath!, Encoding.UTF8);
        Assert.Contains("纯文本内容", text, StringComparison.Ordinal);
        Assert.DoesNotContain("指令清单", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 标签会进文件名且非法字符被替换()
    {
        var result = SimulatedPrintWriter.Write(
            Request(_dir, label: "退/菜单", kind: "kitchen"),
            "2026-10-31 19:10:00");

        var name = Path.GetFileName(result.FilePath!);
        Assert.Contains("kitchen", name, StringComparison.Ordinal);
        // 路径分隔符不能出现在文件名里
        Assert.DoesNotContain("/", name, StringComparison.Ordinal);
        Assert.Contains("退_菜单", name, StringComparison.Ordinal);
    }

    [Fact]
    public void 文件名带时间戳便于按时间排查()
    {
        var result = SimulatedPrintWriter.Write(Request(_dir), "2026-10-31 19:10:00");

        Assert.Contains("20261031-191000", Path.GetFileName(result.FilePath!), StringComparison.Ordinal);
    }
}

/// <summary>投递分发：按模式决定送真机还是写文件。</summary>
public class PrintDispatcherTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        $"yupos-dispatch-{Guid.NewGuid():N}");

    public PrintDispatcherTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private PrintDispatcher Dispatcher(string mode) =>
        new(() => AppMode.Derive(mode), _dir);

    [Fact]
    public void 模拟模式下写文件而不碰真机()
    {
        var result = Dispatcher(AppMode.Dev).Dispatch(
            "厨房打印机",
            new EscPosBuilder(32).Text("测试").Build(),
            "测试内容",
            "kitchen");

        Assert.True(result.Simulated);
        Assert.True(result.Printed);
        Assert.NotNull(result.FilePath);
    }

    [Fact]
    public void 模拟模式判定与运行模式一致()
    {
        Assert.True(Dispatcher(AppMode.Dev).IsSimulating);
        Assert.False(Dispatcher(AppMode.Prod).IsSimulating);
    }

    [Fact]
    public void 生产模式且未配置打印机时明确回绝()
    {
        var result = Dispatcher(AppMode.Prod).Dispatch(
            printerName: null,
            buffer: new EscPosBuilder(32).Text("测试").Build(),
            content: "测试内容",
            kind: "kitchen");

        Assert.False(result.Printed);
        Assert.False(result.Simulated);
        Assert.Contains("未配置打印机", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 生产模式且打印机名空白时也回绝()
    {
        var result = Dispatcher(AppMode.Prod).Dispatch(
            printerName: "   ",
            buffer: new EscPosBuilder(32).Text("测试").Build(),
            content: "测试内容",
            kind: "kitchen");

        Assert.False(result.Printed);
        Assert.Contains("未配置打印机", result.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 生产模式 + 不存在的打印机名：必须**抛/返回失败**，不能静默打到别的打印机。
    /// 静默打到办公室的激光机会让收银员莫名其妙，也可能把一张 58mm 小票打到 A4 上。
    /// </summary>
    [Fact]
    public void 生产模式打印机名无效时明确失败()
    {
        var dispatcher = Dispatcher(AppMode.Prod);

        var ex = Assert.Throws<InvalidOperationException>(() => dispatcher.Dispatch(
            "绝对不存在的打印机名-测试用",
            new EscPosBuilder(32).Text("测试").Build(),
            "测试内容",
            "kitchen"));

        Assert.Contains("打开打印机", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 模拟模式下开钱箱不发送真实指令()
    {
        var result = Dispatcher(AppMode.Dev).OpenCashDrawer("前台小票机");

        Assert.True(result.Simulated);
        Assert.Contains("模拟模式", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 生产模式未配置打印机时开钱箱明确回绝()
    {
        var result = Dispatcher(AppMode.Prod).OpenCashDrawer(null);

        Assert.False(result.Printed);
        Assert.Contains("无法弹钱箱", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 模拟目录指向统一输出目录()
    {
        var dispatcher = new PrintDispatcher(() => AppMode.Derive(AppMode.Dev));

        Assert.EndsWith(OutputPaths.DirectoryName, dispatcher.SimulateDir, StringComparison.Ordinal);
    }
}

/// <summary>
/// 打印性能守卫。
///
/// <para>
/// <b>为什么要有这条</b>：旧版每打一张小票都要起一个 PowerShell 进程并现场编译 C#
/// （实测空启动 736ms + 编译 1295ms），一张小票 1.5~2 秒。
/// C# 版改成进程内 P/Invoke 后是毫秒级 —— 这条测试守着"别再退回进程外调用"。
/// </para>
///
/// <para>
/// 没有真机时无法测 RAW 投递，所以这里测的是**渲染 + 编码 + 落盘**这一段，
/// 它正是旧版慢的主要来源之一（每次都要重新编译代码）。
/// 阈值给得很宽松（100ms），只用来拦住"数量级退化"。
/// </para>
/// </summary>
public class PrintPerformanceTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        $"yupos-perf-{Guid.NewGuid():N}");

    public PrintPerformanceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void 渲染并写出小票应在百毫秒内完成()
    {
        var data = BuildReceiptData();

        // 预热一次：首次调用要初始化编码 provider 与 JIT，不计入
        _ = ReceiptTemplate.BuildBuffer(data);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
        {
            var buffer = ReceiptTemplate.BuildBuffer(data);
            SimulatedPrintWriter.Write(
                new SimulatedPrintRequest("receipt", null, "前台小票机", ReceiptTemplate.RenderText(data), buffer, 32, _dir),
                "2026-10-31 19:10:00");
        }

        sw.Stop();
        var perPrint = sw.ElapsedMilliseconds / 10;

        Assert.True(
            perPrint < 100,
            $"单张小票渲染+落盘耗时 {perPrint}ms，超过 100ms —— 是否又引入了进程外调用或重复编译？");
    }

    private static ReceiptPrintData BuildReceiptData()
    {
        var order = new YuPos.Domain.Entities.Order
        {
            Id = 1,
            OrderNo = "Y20261031-0001",
            TableNo = "6",
            PeopleCount = 3,
            TotalCent = 7100,
            PaidCent = 7100,
            Status = YuPos.Domain.Entities.OrderStatus.Paid,
            PayMethod = YuPos.Domain.Entities.PaymentMethod.Cash,
            CreatedAt = "2026-10-31 18:32:00",
            PaidAt = "2026-10-31 19:02:00"
        };

        var raw = new List<YuPos.Domain.Entities.OrderItem>();
        for (var i = 1; i <= 20; i++)
        {
            raw.Add(new YuPos.Domain.Entities.OrderItem
            {
                Id = i,
                OrderId = 1,
                DishName = $"测试菜品{i}号",
                PriceCent = 1200 + i,
                Qty = 2,
                AmountCent = (1200 + i) * 2,
                ChangeType = YuPos.Domain.Entities.ItemChangeType.Normal,
                PrintKitchen = true,
                CreatedAt = "2026-10-31 18:32:00"
            });
        }

        return new ReceiptPrintData(
            ShopName: "老王大排档",
            ShopPhone: "0755-88886666",
            Title: "消费小票",
            Footer: "谢谢光临，欢迎下次再来！",
            PaperCols: 32,
            Reprint: false,
            Order: order,
            Items: YuPos.Domain.Orders.OrderLineCalculator.Decorate(raw).Lines,
            Payments: []);
    }
}

/// <summary>输出目录解析。</summary>
public class OutputPathsTests
{
    [Fact]
    public void 默认目录是桌面下的统一诊断目录()
    {
        var dir = OutputPaths.Resolve();

        Assert.EndsWith(OutputPaths.DirectoryName, dir, StringComparison.Ordinal);
        Assert.StartsWith(OutputPaths.DesktopDirectory(), dir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void 显式配置优先()
    {
        var configured = Path.Combine(Path.GetTempPath(), "yupos-custom-out");

        Assert.Equal(Path.GetFullPath(configured), OutputPaths.Resolve(configured));
    }

    [Fact]
    public void 配置为空白时退回默认()
    {
        Assert.EndsWith(OutputPaths.DirectoryName, OutputPaths.Resolve("   "), StringComparison.Ordinal);
    }

    [Fact]
    public void 需要时可顺带创建目录()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"yupos-ensure-{Guid.NewGuid():N}");

        try
        {
            Assert.False(Directory.Exists(dir));
            _ = OutputPaths.Resolve(dir, ensure: true);
            Assert.True(Directory.Exists(dir));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("退/菜单", "退_菜单")]
    [InlineData("a:b", "a_b")]
    [InlineData("", "print")]
    [InlineData(null, "print")]
    public void 文件名安全化(string? input, string expected)
    {
        Assert.Equal(expected, OutputPaths.SafeFileName(input));
    }
}

/// <summary>RAW 直连：无法在没有真机的环境下验证投递，但能验证参数与失败路径。</summary>
public class RawPrinterTests
{
    [Fact]
    public void Windows上应报告支持()
    {
        Assert.True(RawPrinter.IsSupported);
    }

    [Fact]
    public void 打印机名为空时拒绝()
    {
        Assert.Throws<ArgumentException>(() => RawPrinter.Send("  ", [0x1b, 0x40]));
    }

    [Fact]
    public void 内容为空时拒绝()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => RawPrinter.Send("任意打印机", []));

        Assert.Contains("内容为空", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 打印机不存在时必须给出**能照着排查的**错误信息，
    /// 而不是一句"打印失败"让收银员无从下手。
    /// </summary>
    [Fact]
    public void 打印机不存在时错误信息可操作()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => RawPrinter.Send("绝对不存在的打印机-XYZ", new EscPosBuilder(32).Text("测试").Build()));

        Assert.Contains("打开打印机", ex.Message, StringComparison.Ordinal);
        Assert.Contains("绝对不存在的打印机-XYZ", ex.Message, StringComparison.Ordinal);
        // 应翻译 Win32 错误码，而不是只丢一个数字
        Assert.DoesNotMatch(@"^打开打印机.*：$", ex.Message);
    }
}

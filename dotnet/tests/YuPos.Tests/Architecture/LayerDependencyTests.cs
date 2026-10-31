using System.Reflection;

namespace YuPos.Tests.Architecture;

/// <summary>
/// 分层依赖方向的守卫测试。
///
/// 为什么要有这组测试：旧版 Node 代码把业务规则散在 IPC 层（59 处显式拒绝），
/// 换个入口就绕过规则。这次重构的第一条硬规矩是"依赖单向、规则只在 Domain"，
/// 而规矩靠人自觉一定会松掉，所以用测试把它钉住。
///
/// 检测手段：读程序集的实际引用列表。比"看 using"可靠 ——
/// 编译器只会把真正用到的程序集写进引用表。
/// 用 Assembly.Load 按名字取程序集，而不是往生产代码里塞"锚点类型"：
/// 生产代码不该为了测试存在。
/// </summary>
public class LayerDependencyTests
{
    /// <summary>领域层绝对不允许出现的依赖（一旦用上，规则就被基础设施绑死了）</summary>
    private static readonly string[] ForbiddenInDomain =
    [
        "PresentationFramework", // WPF
        "PresentationCore",
        "WindowsBase",
        "Microsoft.Data.Sqlite", // 数据库
        "System.Data",
        "System.Net.Http"        // 网络
    ];

    private static readonly string[] UiAssemblies =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase"
    ];

    [Fact]
    public void Domain_只依赖语言本身_不得引用界面_数据库_网络()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Domain");

        var violations = referenced
            .Where(name => ForbiddenInDomain.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            $"YuPos.Domain 不允许引用：{string.Join(", ", violations)}。" +
            "领域层必须只依赖语言本身，否则规则会被基础设施牵着走。");
    }

    [Fact]
    public void Data_不得引用界面()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Data");

        Assert.DoesNotContain(
            referenced,
            name => UiAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Hardware_不得引用数据库()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Hardware");

        Assert.DoesNotContain(
            referenced,
            name => name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 依赖方向必须是单向的：下层不得反向引用上层。
    /// 反向引用会在编译期就失败，这里额外断言一次是为了给出可读的失败信息。
    /// </summary>
    [Fact]
    public void Domain_不得引用任何本解决方案的其它项目()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Domain");

        Assert.DoesNotContain(
            referenced,
            name => name.StartsWith("YuPos.", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 编排层不得引用界面。
    /// </summary>
    /// <remarks>
    /// <b>这条最要紧</b>：编排层（开单 / 退菜 / 出单 / 结算）之所以要独立成一层，
    /// 就是为了能被单元测试直接跑。一旦它引用了 WPF，
    /// 测试就得起窗口才能跑业务逻辑，那这层就白分了。
    /// </remarks>
    [Fact]
    public void Application_不得引用界面()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Application");

        var violations = referenced
            .Where(name => UiAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            $"YuPos.Application 不允许引用：{string.Join(", ", violations)}。" +
            "编排层必须能脱离界面被单测直接调用。");
    }

    /// <summary>编排层只能向下依赖（领域 / 数据 / 硬件），不得引用外壳项目。</summary>
    [Fact]
    public void Application_不得引用外壳项目()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Application");

        Assert.DoesNotContain(referenced, name => name.Equals("YuPos.App", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 编排层必须真的用到领域、数据与硬件 —— 它负责把三者串起来。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这条是"正向"断言：与上面几条相反，这里确认依赖确实存在，
    /// 免得某次误删引用只在运行期才炸。
    /// </para>
    /// <para>
    /// <b>注意"未使用的引用会被编译器剔除"</b>：这条断言曾经因为编排层还没接打印
    /// （于是 Hardware 引用被剔除）而假失败过一次，当时只能先不加。
    /// 现在打印编排（PrintService）已落地，Hardware 被真正使用，这条才立得住。
    /// 将来若又出现假失败，先确认"是不是真的没用"，而不是直接删掉这条。
    /// </para>
    /// </remarks>
    [Fact]
    public void Application_必须引用领域_数据_硬件()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Application");

        foreach (var required in new[] { "YuPos.Domain", "YuPos.Data", "YuPos.Hardware" })
        {
            Assert.True(
                referenced.Contains(required, StringComparer.OrdinalIgnoreCase),
                $"YuPos.Application 应引用 {required}（编排层负责把领域规则、仓储、打印串起来）");
        }
    }

    /// <summary>硬件层不得引用编排层（打印只管字节，不管业务流程）</summary>
    [Fact]
    public void Hardware_不得引用编排层()
    {
        var referenced = ReferencedAssemblyNames("YuPos.Hardware");

        Assert.DoesNotContain(
            referenced,
            name => name.Equals("YuPos.Application", StringComparison.OrdinalIgnoreCase));
    }

    private static string[] ReferencedAssemblyNames(string assemblySimpleName)
    {
        var assembly = Assembly.Load(assemblySimpleName);
        return assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

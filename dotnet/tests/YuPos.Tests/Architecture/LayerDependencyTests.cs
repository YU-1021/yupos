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

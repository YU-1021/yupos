using System.Text;

namespace YuPos.Tests.Schema;

/// <summary>
/// 定位仓库里的基准文件。
///
/// <para>测试是从 <c>bin/Debug/net10.0/</c> 运行的，所以要向上找到仓库根。
/// 找法：从程序集所在目录逐级上溯，找含 <c>dotnet/tests/fixtures</c> 的目录。
/// 比硬编码相对层数可靠（换 TFM 或改输出目录都不会失效）。</para>
/// </summary>
internal static class FixturePaths
{
    /// <summary>期望结构快照（入库，可 CI 比对）</summary>
    public static string ExpectedSchemaV6 => Path.Combine(FixturesDir, "expected-schema-v6.txt");

    /// <summary>现场数据库夹具（不入库；没有时依赖它的测试会跳过并给出提示）</summary>
    public static string ProductionDatabase => Path.Combine(FixturesDir, "production.db");

    public static string FixturesDir { get; } = LocateFixturesDir();

    public static bool HasFile(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

    private static string LocateFixturesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "dotnet", "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        // 找不到就返回一个不存在的路径，让依赖它的测试给出明确失败信息
        return Path.Combine(AppContext.BaseDirectory, "fixtures-not-found");
    }

    /// <summary>读取期望快照并按行拆分，方便逐行比对给出精确差异</summary>
    public static string[] ReadExpectedSchemaLines()
    {
        var text = File.ReadAllText(ExpectedSchemaV6, Encoding.UTF8);
        return SplitLines(text);
    }

    public static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n')
            .Split('\n');
}

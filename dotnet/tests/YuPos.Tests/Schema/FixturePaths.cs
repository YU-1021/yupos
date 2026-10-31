using System.Text;

namespace YuPos.Tests.Schema;

/// <summary>
/// 测试夹具的路径与读写。
/// </summary>
/// <remarks>
/// <b>2026-11-01 变更</b>：原先的夹具（expected-schema-v6.txt、reference-v6.db）
/// 是"用旧版 Node 迁移生成、用来证明 C# 与旧版结构逐字一致"的产物。
/// 旧版已不再使用、结构也已合并成新的干净基线，所以那批夹具被删掉，
/// 改为**由 C# 迁移自己生成**结构基准（见 SchemaBaseline）。
/// </remarks>
public static class FixturePaths
{
    /// <summary>结构基准文件（由 UPDATE_SCHEMA_BASELINE=1 dotnet test 生成/更新）</summary>
    public static string ExpectedSchema => Path.Combine(FixturesDir, "expected-schema.txt");

    /// <summary>含真实经营数据的库（本地复核用，已 gitignore；不存在时相关测试跳过）</summary>
    public static string ProductionDatabase => Path.Combine(FixturesDir, "production.db");

    public static string FixturesDir { get; } = LocateFixturesDir();

    public static bool HasFile(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

    /// <summary>读取结构基准（按行）</summary>
    public static string[] ReadExpectedSchemaLines() =>
        SplitLines(File.ReadAllText(ExpectedSchema, Encoding.UTF8));

    /// <summary>写入结构基准</summary>
    public static void WriteExpectedSchema(string snapshot) =>
        File.WriteAllText(ExpectedSchema, snapshot, new UTF8Encoding(false));

    public static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string LocateFixturesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures");
            if (File.Exists(Path.Combine(candidate, "README.md")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException($"未能从 {AppContext.BaseDirectory} 向上找到 fixtures 目录");
    }
}
namespace YuPos.Tests.Ui;

/// <summary>
/// 定位仓库里的文件（测试从 bin/ 运行，需要向上找到仓库根）。
/// </summary>
internal static class RepoPaths
{
    public static string Root { get; } = Locate();

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "dotnet"))
                && Directory.Exists(Path.Combine(dir.FullName, "src", "renderer")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException($"未能从 {AppContext.BaseDirectory} 向上找到仓库根目录");
    }
}

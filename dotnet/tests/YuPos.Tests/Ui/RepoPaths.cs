namespace YuPos.Tests.Ui;

/// <summary>
/// 定位仓库里的文件（测试从 bin/ 运行，需要向上找到仓库根）。
/// </summary>
/// <remarks>
/// <para>
/// 判定条件是「这个目录下有 <c>dotnet/YuPos.sln</c>」。
/// </para>
/// <para>
/// <b>为什么不再看 <c>src/renderer</c></b>：那个目录是旧 Electron 版的界面代码，
/// 2026-11-22 把它归档到 <c>archive/electron-0.x</c> 分支后，main 上就没有它了 ——
/// 继续用它当路标，删掉 Electron 的那一天全部路径类测试会一起找不到仓库根，
/// 而且是"抛异常"而不是"断言失败"，看起来像环境问题，很容易被误判成机器坏了。
/// 现在只认解决方案文件：那是这套 C# 工程真正的根，不会随别的清理而消失。
/// </para>
/// </remarks>
internal static class RepoPaths
{
    /// <summary>解决方案文件相对于仓库根的路径 —— 也是"这里就是仓库根"的判据</summary>
    private static readonly string SolutionRelativePath = Path.Combine("dotnet", "YuPos.sln");

    public static string Root { get; } = Locate();

    private static string Locate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionRelativePath)))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上找到仓库根目录"
            + $"（判据：存在 {SolutionRelativePath}）");
    }
}

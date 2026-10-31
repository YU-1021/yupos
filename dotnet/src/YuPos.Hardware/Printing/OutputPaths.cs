namespace YuPos.Hardware.Printing;

/// <summary>
/// 输出目录解析：诊断信息、数据备份、模拟打印小票都放这里。
///
/// <para>
/// 优先级：显式配置 &gt; <c>&lt;桌面&gt;\yupos-诊断</c>。
/// </para>
///
/// <para>
/// <b>为什么统一到一个目录</b>：早期诊断、备份、模拟小票各写各的，
/// 很快就把桌面根目录铺满了（用户实际反馈过）。收进一个目录后，桌面只多一个文件夹，
/// 而且"文件到底去哪了"只有一处需要记。
/// </para>
/// </summary>
public static class OutputPaths
{
    /// <summary>默认目录名（与旧版一致，便于新旧版本写到同一个地方）</summary>
    public const string DirectoryName = "yupos-诊断";

    /// <summary>
    /// 解析输出目录。
    /// </summary>
    /// <param name="configured">配置里指定的目录；为空则用默认</param>
    /// <param name="ensure">是否顺带创建目录</param>
    public static string Resolve(string? configured = null, bool ensure = false)
    {
        var dir = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(DesktopDirectory(), DirectoryName)
            : Path.GetFullPath(configured.Trim());

        if (ensure)
        {
            Directory.CreateDirectory(dir);
        }

        return dir;
    }

    /// <summary>
    /// 当前用户的桌面目录。
    /// </summary>
    /// <remarks>
    /// 用 <see cref="Environment.SpecialFolder.DesktopDirectory"/> 而不是拼 <c>%USERPROFILE%\Desktop</c>：
    /// 桌面可能被组策略或 OneDrive 重定向到别处，拼路径会写到错误的位置，
    /// 用户就会说"文件不见了"。
    /// </remarks>
    public static string DesktopDirectory()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return string.IsNullOrEmpty(desktop)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : desktop;
    }

    /// <summary>
    /// 把文本转成可用作文件名的形式（去掉路径分隔符与非法字符）。
    /// </summary>
    public static string SafeFileName(string? name, string fallback = "print")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var result = builder.ToString().Trim();
        return result.Length == 0 ? fallback : result;
    }
}

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YuPos.Data.Files;

/// <summary>
/// 配置文件的位置与读写。
/// </summary>
/// <remarks>
/// <para>
/// <b>放在哪</b>：优先<b>程序目录</b>（绿色部署，改起来最直观：跟 exe 放一起）；
/// 程序目录不可写时（装在 <c>Program Files</c>、普通用户无写权限）自动落到
/// <c>%APPDATA%\yupos\</c>。真实路径由 <see cref="Directory"/> 给出，界面上要显示出来 ——
/// 不能让店主猜"我的配置到底在哪"。
/// </para>
/// <para>
/// <b>怎么写</b>：先写 <c>.tmp</c> 再原子替换。直接覆盖原文件的话，
/// 写到一半断电就得到半个 JSON，程序下次启动读不出来 —— 那是拿菜单开玩笑。
/// 每次写之前把旧文件留成 <c>.bak.&lt;时间戳&gt;</c>，保留最近 <see cref="KeepBackups"/> 份。
/// </para>
/// <para>
/// <b>读不出怎么办</b>：主文件解析失败时自动回退最近一份 <c>.bak</c>，
/// 让人至少还能开门做生意，而不是卡在一个坏文件上。
/// </para>
/// </remarks>
public static class ConfigFiles
{
    /// <summary>保留多少份历史备份</summary>
    public const int KeepBackups = 10;

    /// <summary>
    /// 配置目录：程序目录优先，不可写则回退到 <c>%APPDATA%\yupos</c>。
    /// </summary>
    /// <remarks>
    /// 每次调用都实际试写一个探针文件来判断可写性 —— 只靠"路径像不像 Program Files"
    /// 会误判（有人把程序放在只读网络盘上）。
    /// </remarks>
    public static string Directory()
    {
        var appDir = AppContext.BaseDirectory;

        if (CanWrite(appDir))
        {
            return appDir;
        }

        var roaming = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "yupos");

        System.IO.Directory.CreateDirectory(roaming);

        return roaming;
    }

    /// <summary>某个配置文件的完整路径（走默认目录解析）</summary>
    public static string PathOf(string fileName) =>
        Combine(Directory(), fileName);

    /// <summary>指定目录下某个配置文件的完整路径</summary>
    /// <remarks>
    /// <b>目录按实例传参，不用静态覆盖</b>：配置目录曾经做成进程级静态可覆盖，
    /// 结果并行跑测试时互相串味（一个测试写进去的菜单被另一个测试读到）。
    /// 现在由调用方（生产的启动装配、测试的临时目录）各自持有目录，
    /// 哪个实例读写哪个文件一目了然。
    /// </remarks>
    public static string Combine(string directory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return System.IO.Path.Combine(directory, fileName);
    }

    /// <summary>
    /// 原子写入：写 .tmp（并落盘）→ 备份旧文件 → 替换。
    /// </summary>
    /// <param name="fullPath">目标文件</param>
    /// <param name="content">内容（UTF-8 无 BOM）</param>
    /// <param name="stamp">备份时间戳（由调用方给，便于测试固定时钟）</param>
    /// <param name="isHealthy">
    /// 判断"旧文件值得备份吗"。为 null 时一律备份。
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>为什么要 fsync</b>：原来只 <c>File.WriteAllText</c> 就 <c>File.Move</c>。
    /// 断电时文件系统可能已经有目录项、内容却还在缓存里 —— 结果是"文件在、内容是空的"，
    /// 而"回退最近备份"这条路刚才已经被这次替换跨过去了。
    /// </para>
    /// <para>
    /// <b>为什么旧文件要先查一遍</b>：坏文件被复制成 <c>.bak</c> 之后，
    /// 再遇到主文件损坏时"回退最近备份"就退回了一份同样坏的文件 ——
    /// 备份的意义是"能用的上一版"，不是"上次的字节"。
    /// </para>
    /// </remarks>
    public static void Write(
        string fullPath,
        string content,
        string stamp,
        Func<string, bool>? isHealthy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        ArgumentNullException.ThrowIfNull(content);

        var directory = System.IO.Path.GetDirectoryName(fullPath)!;
        System.IO.Directory.CreateDirectory(directory);

        var temp = fullPath + ".tmp";

        // 无 BOM：记事本、VS Code、Notepad++ 都能正确识别中文。
        // Flush(true) 把内容真正写到盘上，而不是停在 OS 缓存里。
        using (var stream = new FileStream(
                   temp,
                   FileMode.Create,
                   FileAccess.Write,
                   FileShare.None))
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(fullPath) && IsWorthBackingUp(fullPath, isHealthy))
        {
            File.Copy(fullPath, $"{fullPath}.bak.{stamp}", overwrite: true);
            PruneBackups(fullPath);
        }

        // File.Move(overwrite) 在同盘上是原子的替换
        File.Move(temp, fullPath, overwrite: true);
    }

    /// <summary>
    /// 旧文件值不值得留成备份。
    /// </summary>
    /// <remarks>
    /// 读不出来（被占用、没权限）时**照样备份**：那可能是文件系统的问题，
    /// 而不是文件本身坏了，扔掉这份字节才是真的丢数据。
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "备份前的健康检查：判断不了就按'值得备份'处理，不能让它挡住写入。")]
    private static bool IsWorthBackingUp(string fullPath, Func<string, bool>? isHealthy)
    {
        if (isHealthy is null)
        {
            return true;
        }

        try
        {
            var raw = File.ReadAllText(fullPath);

            return isHealthy(raw);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>读取；文件不存在返回 null</summary>
    public static string? Read(string fullPath) =>
        File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;

    /// <summary>最近一份备份的路径；没有返回 null</summary>
    public static string? LatestBackup(string fullPath)
    {
        var directory = System.IO.Path.GetDirectoryName(fullPath)!;
        var name = System.IO.Path.GetFileName(fullPath);

        if (!System.IO.Directory.Exists(directory))
        {
            return null;
        }

        return System.IO.Directory
            .EnumerateFiles(directory, name + ".bak.*")
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>JSON 序列化选项：缩进 + 中文原样（不转 \uXXXX）</summary>
    /// <remarks>
    /// <b><c>AllowReadingFromString</c> 是必需的宽容</b>：现场配置里
    /// <c>"paperCols": "32"</c>（数字写成字符串）真实存在过 —— 手改文件的人不知道
    /// JSON 有类型。没有这一条，整份 <c>app-config.json</c> 会解析失败、
    /// 回退成默认值，店主的打印机与桌台一起消失。宁可读得宽容，也不要"读不动就重来"。
    /// </remarks>
    public static JsonSerializerOptions Json { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static bool CanWrite(string directory)
    {
        try
        {
            var probe = System.IO.Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");

            File.WriteAllText(probe, "x");
            File.Delete(probe);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 只读目录（Program Files / 网络盘）会走到这里 —— 回退到用户目录
            return false;
        }
    }

    private static void PruneBackups(string fullPath)
    {
        var directory = System.IO.Path.GetDirectoryName(fullPath)!;
        var name = System.IO.Path.GetFileName(fullPath);

        var stale = System.IO.Directory
            .EnumerateFiles(directory, name + ".bak.*")
            .OrderByDescending(f => f, StringComparer.Ordinal)
            .Skip(KeepBackups)
            .ToList();

        foreach (var file in stale)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 删不掉旧备份不影响本次写入，留着也无害
            }
        }
    }
}

using System.Runtime.InteropServices;
using System.Text;
using YuPos.Hardware.Printing;

namespace YuPos.Tests.Architecture;

/// <summary>
/// 环境门禁：这些小票打印机相关的前提一旦被破坏，问题会在**实机上**才暴露，
/// 所以放在单测里，每次构建都验一遍。
/// </summary>
public class EnvironmentTests
{
    /// <summary>
    /// 热敏小票机走 GB18030。
    /// .NET Core 起该代码页需要显式注册 provider，忘了注册就是
    /// "No data is available for encoding …"，而本机跑单测看不出打印乱码，要实机才炸。
    /// 另外若有人为了减小体积打开 InvariantGlobalization，也会走到同一个失败。
    /// </summary>
    [Fact]
    public void GB18030_必须可用()
    {
        var gb = Gb18030.Instance;
        Assert.Equal(Gb18030.CodePage, gb.CodePage);
        Assert.Equal(54936, gb.CodePage);
    }

    /// <summary>
    /// 必须用**完整 GB18030**（54936），不能用 GBK（936）。
    ///
    /// <para>
    /// 这条是逐字节比对抓出来的真实缺陷：<c>▶</c>（U+25B6）在 GBK 里编不出来，
    /// .NET 会静默替换成 <c>?</c>，打出来是「? 少辣」。
    /// 而旧版 iconv-lite 的 GB18030 编成四字节 <c>81 37 9C 34</c>。
    /// </para>
    /// </summary>
    [Fact]
    public void 必须用完整GB18030而不是GBK()
    {
        var gb = Gb18030.Instance;

        // 箭头等四字节字符必须能编出来，且与旧版一致
        Assert.Equal(new byte[] { 0x81, 0x37, 0x9C, 0x34 }, gb.GetBytes("▶"));

        // GBK（936）编不出来，会退化成 '?' —— 这正是不能用它的原因
        var gbk = Encoding.GetEncoding(936);
        Assert.Equal(new byte[] { 0x3F }, gbk.GetBytes("▶"));

        Assert.NotEqual(gbk.CodePage, gb.CodePage);
    }

    [Fact]
    public void 中文经GB18030编码后应能原样解回()
    {
        const string text = "蒜蓉小龙虾（大份） ￥38.00 桌号 12";
        var gb = Gb18030.Instance;

        var bytes = gb.GetBytes(text);
        var roundTrip = gb.GetString(bytes);

        Assert.Equal(text, roundTrip);

        // 中文在 GB18030 里是双字节：字节数应明显多于字符数
        Assert.True(bytes.Length > text.Length, "GB18030 下中文应为双字节");
    }

    /// <summary>注册可重复调用：重复注册不该抛异常，也不该有副作用</summary>
    [Fact]
    public void 重复注册编码provider应安全()
    {
        Gb18030.EnsureRegistered();
        Gb18030.EnsureRegistered();

        Assert.Equal(936, Encoding.GetEncoding(936).CodePage);
    }

    /// <summary>
    /// 目标框架必须是 .NET 10：.NET 8 与 9 都在 2026-11 到期，
    /// 有人把 TFM 改回 8/9 就等于把项目放到"下个月就没人修"的运行时上。
    /// </summary>
    [Fact]
    public void 运行时必须是NET10()
    {
        var description = RuntimeInformation.FrameworkDescription;
        Assert.Contains(".NET 10", description, StringComparison.Ordinal);
    }

    /// <summary>必须是 64 位进程：收银机上是 x64，32 位会造成大内存时的莫名失败</summary>
    [Fact]
    public void 必须是64位进程()
    {
        Assert.Equal(8, IntPtr.Size);
    }
}

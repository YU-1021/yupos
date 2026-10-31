using System.Text;

namespace YuPos.Hardware.Printing;

/// <summary>
/// GB18030 编码入口 —— 热敏小票机的中文全靠它。
///
/// <para><b>这里踩过两个真实的坑，都记下来免得后人再踩：</b></para>
///
/// <para>
/// <b>坑一：.NET Core 起不再默认提供遗留代码页。</b>
/// <c>Encoding.GetEncoding(...)</c> 会直接抛
/// <c>NotSupportedException: No data is available for encoding …</c>，
/// 必须显式注册 <c>CodePagesEncodingProvider</c>。
/// </para>
///
/// <para>
/// <b>坑二（更隐蔽）：代码页 936 是 GBK，不是 GB18030。</b>
/// GBK 编不出 GB18030 的四字节字符 —— 例如厨房单与出菜单上的 <c>▶</c>（U+25B6）
/// 会被 .NET <b>静默替换成 <c>?</c></b>，打出来就是「? 少辣」。
/// 逐字节比对才发现它（期望 <c>81 37 9C 34</c>，实际 <c>3F</c>）。
/// <b>必须用 54936</b>，那才是完整 GB18030，与旧版 iconv-lite 的结果一致。
/// </para>
///
/// <para>
/// 另有两个容易忽略的前提：不能开 <c>InvariantGlobalization</c>
/// （见 Directory.Build.props）；.NET 10 已把 provider 并入共享框架，
/// 所以<b>不需要</b>再引 System.Text.Encoding.CodePages 包（引了会被 NU1510 拦下）。
/// </para>
///
/// <para>统一从这里取编码，避免各处自己 GetEncoding 时用错代码页或忘了注册。</para>
/// </summary>
public static class Gb18030
{
    /// <summary>
    /// 完整 GB18030 的代码页。
    /// </summary>
    /// <remarks>
    /// <b>不要改成 936</b>：936 是 GBK，编不出四字节字符（如 <c>▶</c>），
    /// 会静默变成 <c>?</c>。这个值有测试守着。
    /// </remarks>
    public const int CodePage = 54936;

    private static readonly Lazy<Encoding> LazyInstance = new(() =>
    {
        EnsureRegistered();
        return Encoding.GetEncoding(CodePage);
    });

    private static int _registered;

    /// <summary>GB18030 编码实例（首次访问时自动完成 provider 注册）</summary>
    public static Encoding Instance => LazyInstance.Value;

    /// <summary>
    /// 注册代码页 provider。可重复调用；
    /// 进程启动早期调用一次即可，其余地方直接取 <see cref="Instance"/>。
    /// </summary>
    public static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1)
        {
            return;
        }

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}

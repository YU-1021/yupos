using System.Text;

namespace YuPos.Hardware.Printing;

/// <summary>
/// GB18030（代码页 936）编码入口 —— 热敏小票机的中文全靠它。
///
/// 这里踩过一个真实的坑，记录下来免得后人再踩：
/// .NET Core 起**不再默认提供遗留代码页**，<c>Encoding.GetEncoding(936)</c> 会直接抛
/// <c>NotSupportedException: No data is available for encoding 936</c>。
/// 必须显式注册 <c>CodePagesEncodingProvider</c>。
///
/// 另有两个容易忽略的前提：
///   1. 不能开 <c>InvariantGlobalization</c>（见 Directory.Build.props）；
///   2. .NET 10 已把该 provider 并入共享框架，所以**不需要**再引
///      System.Text.Encoding.CodePages 包（引了会被 NU1510 拦下）。
///
/// 统一从这里取编码，避免各处自己 GetEncoding 时忘了注册。
/// </summary>
public static class Gb18030
{
    private static readonly Lazy<Encoding> LazyInstance = new(() =>
    {
        EnsureRegistered();
        return Encoding.GetEncoding(936);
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

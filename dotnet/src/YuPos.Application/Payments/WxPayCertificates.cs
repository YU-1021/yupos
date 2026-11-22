using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace YuPos.Application.Payments;

/// <summary>
/// 商户证书三件套的体检结果。
/// </summary>
/// <param name="Ok">三份文件都能读、且格式对</param>
/// <param name="Message">给店主看的一句话</param>
/// <param name="SerialNo">商户证书序列号（大写十六进制）；读不到时为空</param>
/// <param name="NotAfter">证书有效期截止</param>
public sealed record WxPayCertState(
    bool Ok,
    string Message,
    string? SerialNo = null,
    DateTime? NotAfter = null);

/// <summary>
/// 商户证书的读取与体检。
/// </summary>
/// <remarks>
/// <para>
/// APIv3 需要三份文件，缺一份都会在某个环节失败，而且<b>失败信息极其笼统</b>
/// （多半就是一句 <c>SIGN_ERROR</c> 或一次 TLS 握手失败）。所以这里把它们
/// 拆开逐个检查，把"到底缺什么"直接说出来。
/// </para>
/// <para>
/// <b>证书序列号从证书里读，不让人手填</b>：它要出现在每个请求的
/// <c>Authorization</c> 头里，手抄 40 位十六进制几乎必错，而错了只报签名失败。
/// </para>
/// </remarks>
public static class WxPayCertificates
{
    /// <summary>证书目录名（与 <c>app-config.json</c> 同根）</summary>
    public const string FolderName = "cert";

    /// <summary>默认文件名（与商户平台下载出来的一致，不改名最省事）</summary>
    public const string DefaultCertFile = "apiclient_cert.pem";

    public const string DefaultKeyFile = "apiclient_key.pem";

    public const string DefaultPublicKeyFile = "pub_key.pem";

    /// <summary>证书目录的完整路径</summary>
    public static string Folder(string configDirectory) =>
        Path.Combine(configDirectory, FolderName);

    /// <summary>
    /// 确保证书目录存在，并在里面放一份"放哪几个文件"的说明。
    /// </summary>
    /// <remarks>
    /// 只在说明文件不存在时写 —— 店主自己改过那份说明就不该被程序覆盖。
    /// 这一步不报错：目录建不出来（只读盘）不该拦着程序启动，收现金照常。
    /// </remarks>
    public static void EnsureFolder(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);

        try
        {
            var folder = Folder(configDirectory);
            Directory.CreateDirectory(folder);

            var readme = Path.Combine(folder, "README.txt");

            if (File.Exists(readme))
            {
                return;
            }

            File.WriteAllText(
                readme,
                """
                微信支付证书目录（APIv3 · 付款码支付）

                把商户平台下载的三个文件放进本目录，文件名保持默认：

                  apiclient_cert.pem    商户 API 证书（程序从它里面读证书序列号）
                  apiclient_key.pem     商户 API 私钥（下载后会保存一次，请自行备份）
                  pub_key.pem           微信支付公钥（用于验证微信的应答）

                然后在「设置 → 微信支付」里填：
                  商户号 / AppID / APIv3 密钥（32 字节）/ 微信支付公钥 ID

                填完点「测试连接」——它会用一个不存在的单号查一次单，
                能正确回「订单不存在」就说明配通了，不产生任何交易。

                注意：
                - 这三个文件绝不要提交到代码仓库，也不要发给别人。
                - 证书有有效期（通常 5 年），到期前程序会在设置页提示。
                - 没有商户号就直接留空，微信收款会显示未开通，收现金不受影响。

                详细步骤见程序目录下的 docs/wechat-pay-v3.md。
                """);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 只读盘上建不出来：不拦启动，界面上会显示"证书读不出来"
        }
    }

    /// <summary>把配置里的文件名解析成绝对路径（空名字回落到默认名）</summary>
    public static string Resolve(string configDirectory, string? fileName)
    {
        var name = string.IsNullOrWhiteSpace(fileName)
            ? DefaultCertFile
            : Path.GetFileName(fileName.Trim());

        return Path.Combine(Folder(configDirectory), name);
    }

    /// <summary>
    /// 读三份文件，给出人话结论。
    /// </summary>
    /// <param name="configDirectory">配置目录（证书在它下面的 <c>cert/</c>）</param>
    /// <param name="certFile">商户证书文件名</param>
    /// <param name="keyFile">商户私钥文件名</param>
    /// <param name="publicKeyFile">微信支付公钥文件名</param>
    public static WxPayCertState Describe(
        string configDirectory,
        string? certFile,
        string? keyFile,
        string? publicKeyFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);

        var certPath = Resolve(configDirectory, certFile ?? DefaultCertFile);
        var keyPath = Resolve(configDirectory, keyFile ?? DefaultKeyFile);
        var pubPath = Resolve(configDirectory, publicKeyFile ?? DefaultPublicKeyFile);

        var missing = new List<string>(3);

        if (!File.Exists(certPath))
        {
            missing.Add(Path.GetFileName(certPath));
        }

        if (!File.Exists(keyPath))
        {
            missing.Add(Path.GetFileName(keyPath));
        }

        if (!File.Exists(pubPath))
        {
            missing.Add(Path.GetFileName(pubPath));
        }

        if (missing.Count > 0)
        {
            return new WxPayCertState(
                false,
                $"缺文件：{string.Join("、", missing)}（应放在 {Folder(configDirectory)}）");
        }

        // 商户证书：能读出序列号与有效期才算数
        string serial;
        DateTime notAfter;

        try
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(certPath);

            // GetSerialNumberString 才是"正序"的十六进制；
            // X509Certificate2.SerialNumber 是 Windows 的小端字节序，直接拿去比对必错
            serial = certificate.GetSerialNumberString().ToUpperInvariant();
            notAfter = certificate.NotAfter;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            return new WxPayCertState(
                false,
                $"商户证书读不出来（{Path.GetFileName(certPath)}）：{ex.Message}");
        }

        // 私钥：必须能被 RSA 导入，否则每个请求都会签名失败
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(keyPath));
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException)
        {
            return new WxPayCertState(
                false,
                $"商户私钥读不出来（{Path.GetFileName(keyPath)}）：{ex.Message}",
                serial,
                notAfter);
        }

        // 微信支付公钥：同样要能被 RSA 导入
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(pubPath));
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException)
        {
            return new WxPayCertState(
                false,
                $"微信支付公钥读不出来（{Path.GetFileName(pubPath)}）：{ex.Message}",
                serial,
                notAfter);
        }

        var daysLeft = (int)Math.Floor((notAfter - DateTime.Now).TotalDays);

        var expiry = daysLeft < 0
            ? $"**已过期 {(-daysLeft)} 天**，微信会拒绝所有请求"
            : daysLeft <= 30
                ? $"还有 {daysLeft} 天到期，尽快在商户平台重新申请"
                : $"有效期至 {notAfter:yyyy-MM-dd}";

        return new WxPayCertState(
            true,
            $"证书序列号 {serial}　{expiry}",
            serial,
            notAfter);
    }

    /// <summary>只读序列号（给请求头用）；读不到返回 null</summary>
    public static string? SerialNo(string certPath)
    {
        try
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(certPath);
            return certificate.GetSerialNumberString().ToUpperInvariant();
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            return null;
        }
    }

    /// <summary>读商户私钥 PEM 原文（给签名用）</summary>
    public static string? ReadPrivateKeyPem(string keyPath)
    {
        try
        {
            return File.Exists(keyPath) ? File.ReadAllText(keyPath) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

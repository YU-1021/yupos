using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Payments;
using YuPos.Application.Settings;
using YuPos.Domain;
using YuPos.Domain.Payments;
using YuPos.Domain.Runtime;

namespace YuPos.App.Views;

/// <summary>
/// 系统设置：店铺信息、运行模式、票据、微信支付、操作员。
///
/// <para>
/// 配置改的是内存里那份 <see cref="AppSettings"/>，点保存才写回文件 ——
/// 改一半就生效会让"我刚改了什么"变得说不清。
/// </para>
/// </summary>
public partial class SettingsPage : UserControl
{
    private readonly AppServices _services;
    private readonly SettingsService _settings;
    private readonly AppSettings _config;

    public SettingsPage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _services = services;
        _settings = services.SettingsAdmin;
        _config = services.Settings;

        InitializeComponent();

        ReceiptPaperBox.ItemsSource = PaperOptions();
        KitchenPaperBox.ItemsSource = PaperOptions();

        LoadSettings();
        ReloadPasswordState();

        FooterText.Text = $"配置文件：{_settings.SettingsFile}";
    }

    // ─────────────────────── 配置 ───────────────────────

    private void LoadSettings()
    {
        ShopNameBox.Text = _config.App.ShopName;
        ShopPhoneBox.Text = _config.App.ShopPhone;
        MachineNoBox.Text = _config.App.MachineNo;
        OrderNoPrefixBox.Text = _config.App.OrderNoPrefix;
        CutHourBox.Text = _config.App.BizDayCutHour.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        OutputDirBox.Text = _config.App.OutputDir;
        LogDirBox.Text = _config.App.LogDir;
        LogKeepDaysBox.Text = _config.App.LogKeepDays.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        UpdateLogPathHint();

        // 模式：配置里是空的（未指定）时按"是否在模拟"来显示，避免默认就进生产
        var isDev = _services.IsSimulating;
        DevRadio.IsChecked = isDev;
        ProdRadio.IsChecked = !isDev;
        UpdateModeWarning();

        ReceiptTitleBox.Text = _config.Receipt.Title;
        ReceiptFooterBox.Text = _config.Receipt.Footer;
        ReceiptPaperBox.SelectedIndex = _config.Receipt.PaperCols == 48 ? 1 : 0;
        PrintTwoCopiesCheck.IsChecked = _config.Receipt.PrintTwoCopies;

        KitchenPaperBox.SelectedIndex = _config.Kitchen.PaperCols == 48 ? 1 : 0;
        KitchenRemarkCheck.IsChecked = _config.Kitchen.PrintRemark;

        WxEnabledCheck.IsChecked = _config.Pay.WxPay.Enabled;
        WxMchIdBox.Text = _config.Pay.WxPay.MchId;
        WxAppIdBox.Text = _config.Pay.WxPay.AppId;
        // **不回填完整密钥**：密钥一旦显示在界面上，就可能被截图、被路过的人看见；
        // 这里只给"配置过没有"，要改就整条重输（留空表示不改）
        WxApiV3KeyBox.Password = string.Empty;
        WxApiV3KeyBox.ToolTip = _config.Pay.WxPay.HasApiV3Key
            ? "已配置 APIv3 密钥（不回显）。要换就整条重输，留空表示不改。"
            : "还没填 APIv3 密钥。商户平台 → 账户中心 → API 安全 → 设置 APIv3 密钥。";
        WxPublicKeyIdBox.Text = _config.Pay.WxPay.WeChatPayPublicKeyId;
        WxCertFileBox.Text = _config.Pay.WxPay.MerchantCertFile;
        WxKeyFileBox.Text = _config.Pay.WxPay.MerchantKeyFile;
        WxPubKeyFileBox.Text = _config.Pay.WxPay.WeChatPayPublicKeyFile;
        WxMockCheck.IsChecked = _config.Pay.WxPay.Mock;

        ShowWeChatCertState();
    }

    /// <summary>
    /// 把证书状态摊在界面上：读得到就显示序列号与有效期，读不到就说清缺哪个文件。
    /// </summary>
    /// <remarks>
    /// <b>为什么要显示序列号</b>：它出现在每个请求的 <c>Authorization</c> 头里。
    /// 配错证书时的报错是笼统的 <c>SIGN_ERROR</c>，只有把"程序实际用的是哪张证书"
    /// 摆出来，人才知道是文件放错了还是商户平台那边绑错了。
    /// </remarks>
    private void ShowWeChatCertState()
    {
        var cert = WxPayCertificates.Describe(
            _services.ConfigDirectory,
            WxCertFileBox.Text,
            WxKeyFileBox.Text,
            WxPubKeyFileBox.Text);

        WxCertStatusText.Text = cert.Message;
        WxCertStatusText.Foreground = (Brush)FindResource(cert.Ok ? "Ok" : "Danger");
    }

    private void UpdateModeWarning()
    {
        // 切到生产前提醒一句：模拟模式下写的单据都在诊断目录里，切过去才开始真打
        var goingProd = ProdRadio.IsChecked == true;

        ModeWarningText.Text = goingProd
            ? "切到生产模式后，打印会真的送到打印机、收款会真的走微信。请确认打印机已登记并测试过。"
            : "当前是模拟模式：不会真扣款、不会真打印。";

        ModeWarningText.Foreground = (Brush)FindResource(goingProd ? "Ok" : "Danger");
        ModeWarningText.Visibility = Visibility.Visible;
    }

    /// <summary>把桌台/操作员/打印机导出成一个文件（备份、换机器用）</summary>
    private void OnExportConfig(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出配置",
            FileName = "app-config.json",
            Filter = "配置文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            System.IO.File.WriteAllText(
                dialog.FileName,
                _settings.ExportText(),
                new System.Text.UTF8Encoding(false));

            MessageBox.Show($"已导出到 {dialog.FileName}", "导出配置", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"写文件失败：{ex.Message}", "导出配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>导入一份配置（覆盖式：整份替换桌台/操作员/打印机）</summary>
    private void OnImportConfig(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入配置",
            Filter = "配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (MessageBox.Show(
                $"会用「{System.IO.Path.GetFileName(dialog.FileName)}」整份替换现有的桌台、操作员与打印机（含登录口令）。\n\n历史订单不受影响。确定导入？",
                "导入配置",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }

        try
        {
            // 文件大小先挡一道：一个几百 MB 的假文件会在界面线程上解析很久，
            // 看起来就像程序卡死了
            var info = new System.IO.FileInfo(dialog.FileName);

            if (info.Length > MaxImportBytes)
            {
                MessageBox.Show(
                    $"这个文件有 {info.Length / 1024 / 1024} MB，不像配置文件（上限 {MaxImportBytes / 1024 / 1024} MB）",
                    "导入配置",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _settings.Import(System.IO.File.ReadAllText(dialog.FileName));

            LoadSettings();
            MessageBox.Show("已导入配置", "导入配置", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (DomainException ex)
        {
            MessageBox.Show(ex.Message, "导入配置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // 文件被别的程序占用 / 没有读权限：说清楚，别让它穿到全局兜底去整页重建
            MessageBox.Show(
                $"读不了这个文件：{ex.Message}（被别的程序占用？先关掉 Excel/记事本再试）",
                "导入配置",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    /// <summary>配置文件导入的大小上限（正常 app-config.json 只有几 KB）</summary>
    private const long MaxImportBytes = 8L * 1024 * 1024;

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ShopNameBox.Text))
            {
                throw new DomainValidationException("店铺名称不能为空（它是小票抬头）");
            }

            _config.App.ShopName = ShopNameBox.Text.Trim();
            _config.App.ShopPhone = ShopPhoneBox.Text.Trim();
            _config.App.MachineNo = MachineNoBox.Text.Trim();
            _config.App.OrderNoPrefix = string.IsNullOrWhiteSpace(OrderNoPrefixBox.Text)
                ? "Y"
                : OrderNoPrefixBox.Text.Trim();
            // 两个目录都先校验成绝对路径：填错一个字（比如带了个英文冒号）
            // 会让 Path 在运行时抛异常，而那时程序已经"保存成功"了，
            // 表现就是"日志不再更新，重启后还报错"。在这里当场拦住。
            _config.App.OutputDir = NormalizeDirectory(OutputDirBox.Text, "输出目录");
            _config.App.LogDir = NormalizeDirectory(LogDirBox.Text, "日志目录");

            // 保留天数：0 = 永不过期。这是"要不要删掉历史日志"的决定，
            // 填错一个字符就悄悄变成"全删"或"永不删"，所以必须当场校验。
            if (!int.TryParse(LogKeepDaysBox.Text.Trim(), out var logKeepDays) || logKeepDays < 0)
            {
                throw new DomainValidationException(
                    "日志保留天数要填 0 或正整数（0 = 永不过期，推荐）");
            }

            _config.App.LogKeepDays = logKeepDays;
            _config.App.Mode = ProdRadio.IsChecked == true ? AppMode.Prod : AppMode.Dev;

            // 营业日切点：必须是 0~23 的整数，越界当场说清楚而不是默默回落
            if (!int.TryParse(CutHourBox.Text.Trim(), out var cutHour) || cutHour is < 0 or > 23)
            {
                throw new DomainValidationException(
                    "营业日切点要填 0~23 的整数（大排档一般填 5：凌晨 5 点前算前一天）");
            }

            _config.App.BizDayCutHour = cutHour;

            // 留空就用默认值（模板里也有一道兜底，两处一致）
            _config.Receipt.Title = string.IsNullOrWhiteSpace(ReceiptTitleBox.Text)
                ? YuPos.Hardware.Printing.Templates.ReceiptTemplate.DefaultTitle
                : ReceiptTitleBox.Text.Trim();

            _config.Receipt.Footer = ReceiptFooterBox.Text.Trim();
            _config.Receipt.PaperCols = ReceiptPaperBox.SelectedIndex == 1 ? 48 : 32;
            _config.Receipt.PrintTwoCopies = PrintTwoCopiesCheck.IsChecked == true;

            _config.Kitchen.PaperCols = KitchenPaperBox.SelectedIndex == 1 ? 48 : 32;
            _config.Kitchen.PrintRemark = KitchenRemarkCheck.IsChecked == true;

            _config.Pay.WxPay.Enabled = WxEnabledCheck.IsChecked == true;
            _config.Pay.WxPay.MchId = WxMchIdBox.Text.Trim();
            _config.Pay.WxPay.AppId = WxAppIdBox.Text.Trim();
            _config.Pay.WxPay.WeChatPayPublicKeyId = WxPublicKeyIdBox.Text.Trim();

            // 留空 = 不改原有密钥（界面上本来也不回填，避免"看起来是空的其实有"）
            if (!string.IsNullOrWhiteSpace(WxApiV3KeyBox.Password))
            {
                _config.Pay.WxPay.ApiV3Key = WxApiV3KeyBox.Password;
            }

            _config.Pay.WxPay.MerchantCertFile = WxCertFileBox.Text.Trim();
            _config.Pay.WxPay.MerchantKeyFile = WxKeyFileBox.Text.Trim();
            _config.Pay.WxPay.WeChatPayPublicKeyFile = WxPubKeyFileBox.Text.Trim();
            _config.Pay.WxPay.Mock = WxMockCheck.IsChecked == true;

            _settings.SaveSettings(_config);

            // 日志目录当下就切过去：不重启也能在新位置看到"设置已保存"这条记录。
            // 建不出目录时 AppLog 自己静默降级（不再写日志），不会反过来打断保存。
            YuPos.App.Diagnostics.AppLog.Init(
                _config.App.OutputDir,
                _config.App.LogDir,
                _config.App.LogKeepDays);
            UpdateLogPathHint();

            // 顶栏的模式文字/店名、自检面板的路径都要跟着变 ——
            // 否则"把模拟改成生产"之后顶栏还挂着"模拟模式"，人会以为没生效
            _services.NotifySettingsChanged();

            UpdateModeWarning();
            ShowSettingsMessage(
                $"已保存。模式：{(_config.App.Mode == AppMode.Prod ? "生产" : "模拟")}（下一次打印/收款即按新模式走）",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowSettingsMessage(ex.Message, isError: true);
        }
    }

    // ─────────────────────── 登录口令 ───────────────────────

    /// <summary>刷新"当前是否设了口令"的说明</summary>
    private void ReloadPasswordState()
    {
        var has = YuPos.Data.Security.PasswordHasher.HasPassword(_config.App.LoginPasswordHash);

        CurrentPasswordText.Text = has
            ? "当前：已设口令（开机需要输入口令才能进入）"
            : "当前：免口令（开机直接进入）";

        CurrentPasswordText.Foreground = (Brush)FindResource(has ? "Ok" : "Muted");
        NewPasswordBox.Clear();
        ConfirmPasswordBox.Clear();
        PasswordMessageText.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 保存登录口令。
    /// </summary>
    /// <remarks>
    /// 留空 = 清除口令（改成免口令）。两次输入必须一致 ——
    /// 口令是隐藏输入的，打错了当场看不出来，只能靠"输两遍"兜住。
    /// </remarks>
    private void OnSavePassword(object sender, RoutedEventArgs e)
    {
        try
        {
            var first = NewPasswordBox.Password;
            var second = ConfirmPasswordBox.Password;

            if (first != second)
            {
                throw new DomainValidationException("两次输入的口令不一致");
            }

            _config.App.LoginPasswordHash = YuPos.Data.Security.PasswordHasher.Hash(first) ?? string.Empty;
            _settings.SaveSettings(_config);

            ReloadPasswordState();
            ShowPasswordMessage(
                first.Length == 0 ? "已清除口令：以后开机直接进入" : "已设置口令：下次启动需要输入口令",
                isError: false);
        }
        catch (DomainException ex)
        {
            ShowPasswordMessage(ex.Message, isError: true);
        }
    }

    /// <summary>
    /// 用界面上的值试连一次，验证商户资料到底对不对。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么查一个不存在的单号</b>：这是唯一"零金额、零副作用"还能验证全链路的请求。
    /// 微信会正常走鉴权与签名，然后回 <c>ORDER_NOT_EXIST</c> ——
    /// <b>能正确回这个错误，就说明私钥、证书序列号、商户号、网络全都通了</b>。
    /// </para>
    /// <para>
    /// 反过来，不同的错误指向不同的问题，界面直接把结论说出来：
    /// 签名类 → 证书/私钥配错；商户号类 → 商户号或 AppID 不对；
    /// 连不上 → 网络或防火墙。比让店主对着 <c>SIGN_ERROR</c> 猜要省太多时间。
    /// </para>
    /// <para>
    /// <b>不落盘</b>：测试用的是界面上的当前值，不要求先保存 ——
    /// 否则"改一个字段就要先存一遍"会让试错变得很难受。
    /// </para>
    /// </remarks>
    private async void OnTestWx(object sender, RoutedEventArgs e)
    {
        TestWxButton.IsEnabled = false;
        WxCertStatusText.Foreground = (Brush)FindResource("Muted");
        WxCertStatusText.Text = "正在测试…（会用本机商户资料查一个不存在的单号，不产生任何交易）";

        try
        {
            // 用界面上的值临时装配，密钥留空时沿用已保存的那条
            var probe = new AppSettings.WxPaySection
            {
                Enabled = true,
                MchId = WxMchIdBox.Text.Trim(),
                AppId = WxAppIdBox.Text.Trim(),
                ApiV3Key = string.IsNullOrWhiteSpace(WxApiV3KeyBox.Password)
                    ? _config.Pay.WxPay.ApiV3Key
                    : WxApiV3KeyBox.Password,
                WeChatPayPublicKeyId = WxPublicKeyIdBox.Text.Trim(),
                MerchantCertFile = WxCertFileBox.Text.Trim(),
                MerchantKeyFile = WxKeyFileBox.Text.Trim(),
                WeChatPayPublicKeyFile = WxPubKeyFileBox.Text.Trim(),
                ApiBase = _config.Pay.WxPay.ApiBase
            };

            var options = WxPayV3Options.TryCreate(probe, _services.ConfigDirectory, out var problem);

            if (options is null)
            {
                ShowCertState(false, $"还差一步：{problem}");
                return;
            }

            using var channel = new WxPayV3Channel(options);
            var outTradeNo = "POSTEST" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var call = await channel.QueryAsync(outTradeNo, CancellationToken.None);

            if (call.TransportError is not null)
            {
                ShowCertState(false, $"连不上微信支付：{call.TransportError}（检查网络/代理/防火墙）");
                return;
            }

            var code = call.Response.ErrCode;
            var text = WeChatErrorCodes.ToText(code, call.Response.ErrCodeDes);

            if (string.Equals(code, "ORDER_NOT_EXIST", StringComparison.Ordinal)
                || string.Equals(code, "ORDERNOTEXIST", StringComparison.Ordinal))
            {
                ShowCertState(true, $"连接正常 ✓ 商户号与签名都通了（微信回「订单不存在」，这是预期的）。序列号 {options.SerialNo}");
                return;
            }

            ShowCertState(false, $"微信回了「{code}」：{text}");
        }
        catch (DomainException ex)
        {
            ShowCertState(false, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CryptographicException)
        {
            ShowCertState(false, $"测试失败：{ex.Message}");
        }
        finally
        {
            TestWxButton.IsEnabled = true;
        }
    }

    private void ShowCertState(bool ok, string message)
    {
        WxCertStatusText.Text = message;
        WxCertStatusText.Foreground = (Brush)FindResource(ok ? "Ok" : "Danger");
    }

    private void ShowPasswordMessage(string message, bool isError)
    {
        PasswordMessageText.Text = message;
        PasswordMessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        PasswordMessageText.Visibility = Visibility.Visible;
    }

    // ─────────────────────── 目录 ───────────────────────

    /// <summary>
    /// 把界面上填的目录规整成绝对路径；留空返回空串（表示"用默认"）。
    /// </summary>
    /// <remarks>
    /// 填错一个字（多余的引号、全角冒号、不存在的盘符）时当场说清楚，
    /// 而不是等保存之后、某次写文件时才在后台炸掉 ——
    /// 那时的表现是"日志不再更新"，谁也想不到是设置里一个字符的事。
    /// </remarks>
    private static string NormalizeDirectory(string? text, string fieldName)
    {
        var value = (text ?? string.Empty).Trim();

        if (value.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new DomainValidationException($"{fieldName}不像一个可用的路径：{value}");
        }
    }

    /// <summary>把"保存后会写到哪里、留多久"写在输入框下面</summary>
    private void UpdateLogPathHint()
    {
        try
        {
            var root = YuPos.App.Diagnostics.AppLog.ResolveRoot(OutputDirBox.Text, LogDirBox.Text);
            var today = Path.Combine(
                root,
                DateTime.Now.ToString(
                    YuPos.App.Diagnostics.AppLog.DayFolderFormat,
                    System.Globalization.CultureInfo.InvariantCulture));

            var retention = int.TryParse(LogKeepDaysBox.Text.Trim(), out var keep) && keep > 0
                ? $"只留最近 {keep} 天（更早的启动时删掉）"
                : "永不过期（不会自动删）";

            LogPathHintText.Text =
                $"保存后写到：{root}{Environment.NewLine}"
                + $"今天的两个文件：{Path.Combine(today, YuPos.App.Diagnostics.AppLog.FullFileName)}"
                + $" 与 {Path.Combine(today, YuPos.App.Diagnostics.AppLog.ErrorFileName)}{Environment.NewLine}"
                + $"留存：{retention}";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            LogPathHintText.Text = "这个路径不可用（检查一下有没有多余字符或写错的盘符）";
        }
    }

    private void OnBrowseOutputDir(object sender, RoutedEventArgs e) =>
        PickFolder(OutputDirBox, "选择输出目录", YuPos.Hardware.Printing.OutputPaths.Resolve());

    private void OnBrowseLogDir(object sender, RoutedEventArgs e) =>
        PickFolder(
            LogDirBox,
            "选择日志目录",
            YuPos.App.Diagnostics.AppLog.Directory ?? YuPos.Hardware.Printing.OutputPaths.Resolve());

    /// <summary>弹一个"选择文件夹"对话框，选中就填进输入框</summary>
    private void PickFolder(TextBox target, string title, string fallback)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };

            var current = target.Text.Trim();
            var start = current.Length > 0 && Directory.Exists(current) ? current : fallback;

            if (Directory.Exists(start))
            {
                dialog.InitialDirectory = start;
            }

            if (dialog.ShowDialog() == true)
            {
                target.Text = dialog.FolderName;
                UpdateLogPathHint();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // 无桌面会话/被组策略禁掉时对话框会打不开：给个能手工填的退路
            ShowSettingsMessage($"打开目录选择框失败：{ex.Message}（可以把路径直接粘进输入框）", isError: true);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "打开目录是给使用者的一次性动作：失败必须原样告诉人，不能再抛出去。")]
    private void OnOpenLogDir(object sender, RoutedEventArgs e)
    {
        try
        {
            // 打开"已生效"的目录（配置里的值），不是输入框里还没保存的值
            var root = YuPos.App.Diagnostics.AppLog.Directory
                ?? YuPos.App.Diagnostics.AppLog.ResolveRoot(_config.App.OutputDir, _config.App.LogDir);

            var today = Path.Combine(
                root,
                DateTime.Now.ToString(
                    YuPos.App.Diagnostics.AppLog.DayFolderFormat,
                    System.Globalization.CultureInfo.InvariantCulture));

            // 有今天的日期文件夹就打开它（日志就在里面），否则打开根目录。都不在就先建根目录
            var dir = Directory.Exists(today) ? today : root;
            Directory.CreateDirectory(dir);

            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowSettingsMessage($"打开日志目录失败：{ex.Message}", isError: true);
        }
    }

    // ─────────────────────── 辅助 ───────────────────────

    private static string[] PaperOptions() => ["32 列（58mm）", "48 列（80mm）"];

    /// <summary>设置保存后的提示（店铺与运行 / 票据两页共用）</summary>
    private void ShowSettingsMessage(string message, bool isError)
    {
        SettingsMessageText.Text = message;
        SettingsMessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        SettingsMessageText.Visibility = Visibility.Visible;
    }
}
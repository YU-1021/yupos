using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Services;
using YuPos.Application.Settings;
using YuPos.Domain;
using YuPos.Domain.Entities;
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
    private readonly ObservableCollection<OperatorRow> _operators = [];

    private long? _editingOperatorId;

    public SettingsPage(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        _services = services;
        _settings = new SettingsService(services.Repositories);
        _config = services.Settings;

        InitializeComponent();

        OperatorGrid.ItemsSource = _operators;
        ReceiptPaperBox.ItemsSource = PaperOptions();
        KitchenPaperBox.ItemsSource = PaperOptions();
        WxSignTypeBox.ItemsSource = new[] { "HMAC-SHA256", "MD5" };

        LoadSettings();
        ReloadOperators();

        FooterText.Text = $"配置文件：{SettingsService.ConfigFile}";
    }

    // ─────────────────────── 配置 ───────────────────────

    private void LoadSettings()
    {
        ShopNameBox.Text = _config.App.ShopName;
        ShopPhoneBox.Text = _config.App.ShopPhone;
        MachineNoBox.Text = _config.App.MachineNo;
        OrderNoPrefixBox.Text = _config.App.OrderNoPrefix;
        OutputDirBox.Text = _config.App.OutputDir;

        // 模式：配置里是空的（未指定）时按"是否在模拟"来显示，避免默认就进生产
        var isDev = _services.IsSimulating;
        DevRadio.IsChecked = isDev;
        ProdRadio.IsChecked = !isDev;
        UpdateModeWarning();

        ReceiptFooterBox.Text = _config.Receipt.Footer;
        ReceiptPaperBox.SelectedIndex = _config.Receipt.PaperCols == 48 ? 1 : 0;
        PrintTwoCopiesCheck.IsChecked = _config.Receipt.PrintTwoCopies;

        KitchenPaperBox.SelectedIndex = _config.Kitchen.PaperCols == 48 ? 1 : 0;
        KitchenRemarkCheck.IsChecked = _config.Kitchen.PrintRemark;

        WxEnabledCheck.IsChecked = _config.Pay.WxPay.Enabled;
        WxMchIdBox.Text = _config.Pay.WxPay.MchId;
        WxAppIdBox.Text = _config.Pay.WxPay.AppId;
        WxApiKeyBox.Password = _config.Pay.WxPay.ApiKey;
        WxSignTypeBox.Text = _config.Pay.WxPay.SignType;
        WxCertFileBox.Text = _config.Pay.WxPay.CertFile;
        WxKeyFileBox.Text = _config.Pay.WxPay.KeyFile;
        WxDeviceInfoBox.Text = _config.Pay.WxPay.DeviceInfo;
        WxMockCheck.IsChecked = _config.Pay.WxPay.Mock;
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
            _config.App.OutputDir = OutputDirBox.Text.Trim();
            _config.App.Mode = ProdRadio.IsChecked == true ? AppMode.Prod : AppMode.Dev;

            _config.Receipt.Footer = ReceiptFooterBox.Text.Trim();
            _config.Receipt.PaperCols = ReceiptPaperBox.SelectedIndex == 1 ? 48 : 32;
            _config.Receipt.PrintTwoCopies = PrintTwoCopiesCheck.IsChecked == true;

            _config.Kitchen.PaperCols = KitchenPaperBox.SelectedIndex == 1 ? 48 : 32;
            _config.Kitchen.PrintRemark = KitchenRemarkCheck.IsChecked == true;

            _config.Pay.WxPay.Enabled = WxEnabledCheck.IsChecked == true;
            _config.Pay.WxPay.MchId = WxMchIdBox.Text.Trim();
            _config.Pay.WxPay.AppId = WxAppIdBox.Text.Trim();
            _config.Pay.WxPay.ApiKey = WxApiKeyBox.Password;
            _config.Pay.WxPay.SignType = WxSignTypeBox.Text;
            _config.Pay.WxPay.CertFile = WxCertFileBox.Text.Trim();
            _config.Pay.WxPay.KeyFile = WxKeyFileBox.Text.Trim();
            _config.Pay.WxPay.DeviceInfo = WxDeviceInfoBox.Text.Trim();
            _config.Pay.WxPay.Mock = WxMockCheck.IsChecked == true;

            SettingsService.Save(_config);

            UpdateModeWarning();
            ShowSettingsMessage($"已保存。模式：{(_config.App.Mode == AppMode.Prod ? "生产" : "模拟")}（重启程序后完全生效）", isError: false);
        }
        catch (DomainException ex)
        {
            ShowSettingsMessage(ex.Message, isError: true);
        }
    }

    // ─────────────────────── 操作员 ───────────────────────

    private void ReloadOperators()
    {
        var keep = _editingOperatorId;

        _operators.Clear();
        foreach (var op in _settings.Operators())
        {
            _operators.Add(new OperatorRow(
                op.Id,
                op.IsEnabled ? op.Name : $"{op.Name}（已停用）",
                SettingsService.RoleText(op.Role),
                YuPos.Data.Security.PasswordHasher.HasPassword(op.PwdHash) ? "已设置" : "免口令",
                op.IsEnabled ? "启用" : "已停用",
                op));
        }

        if (keep is { } id)
        {
            var row = _operators.FirstOrDefault(r => r.Id == id);
            if (row is not null)
            {
                OperatorGrid.SelectedItem = row;
            }
        }
    }

    private void OnOperatorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OperatorGrid.SelectedItem is not OperatorRow row)
        {
            return;
        }

        _editingOperatorId = row.Id;
        OperatorFormTitle.Text = $"修改：{row.Operator.Name}";

        OperatorNameBox.Text = row.Operator.Name;
        CashierRadio.IsChecked = row.Operator.Role == OperatorRole.Cashier;
        ManagerRadio.IsChecked = row.Operator.Role == OperatorRole.Manager;
        OperatorPasswordBox.Password = string.Empty;

        HideOperatorMessage();
    }

    private void OnNewOperator(object sender, RoutedEventArgs e)
    {
        _editingOperatorId = null;
        OperatorFormTitle.Text = "新增操作员";
        OperatorNameBox.Text = string.Empty;
        CashierRadio.IsChecked = true;
        ManagerRadio.IsChecked = false;
        OperatorPasswordBox.Password = string.Empty;
        HideOperatorMessage();
        OperatorNameBox.Focus();
    }

    private void OnSaveOperator(object sender, RoutedEventArgs e)
    {
        RunOperator(() =>
        {
            var role = ManagerRadio.IsChecked == true ? OperatorRole.Manager : OperatorRole.Cashier;
            var password = OperatorPasswordBox.Password;

            if (_editingOperatorId is { } id)
            {
                _settings.RenameOperator(id, OperatorNameBox.Text);
                _settings.SetRole(id, role);

                // 口令留空表示"不改"（编辑时不该把已有口令清掉）
                if (password.Length > 0)
                {
                    _settings.SetPassword(id, password);
                }

                ReloadOperators();
                ShowOperatorMessage($"已保存「{OperatorNameBox.Text.Trim()}」", isError: false);
                return;
            }

            var op = _settings.AddOperator(OperatorNameBox.Text, role, password);

            ReloadOperators();
            _editingOperatorId = op.Id;
            OperatorFormTitle.Text = $"修改：{op.Name}";
            ShowOperatorMessage(
                password.Length > 0
                    ? $"已新增「{op.Name}」（已设口令）"
                    : $"已新增「{op.Name}」（免口令，开机直接进入）",
                isError: false);
        });
    }

    private void OnToggleOperator(object sender, RoutedEventArgs e)
    {
        if (OperatorGrid.SelectedItem is not OperatorRow row)
        {
            ShowOperatorMessage("请先选一个操作员", isError: true);
            return;
        }

        RunOperator(() =>
        {
            _settings.SetEnabled(row.Id, !row.Operator.IsEnabled);
            ReloadOperators();
            ShowOperatorMessage($"「{row.Operator.Name}」已{(row.Operator.IsEnabled ? "停用" : "启用")}", isError: false);
        });
    }

    private void OnDeleteOperator(object sender, RoutedEventArgs e)
    {
        if (OperatorGrid.SelectedItem is not OperatorRow row)
        {
            ShowOperatorMessage("请先选一个操作员", isError: true);
            return;
        }

        if (MessageBox.Show(
                $"确定删除操作员「{row.Operator.Name}」？\n\n（经手过订单的人不允许删除，只能停用）",
                "删除操作员",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            return;
        }

        RunOperator(() =>
        {
            _settings.DeleteOperator(row.Id);
            _editingOperatorId = null;
            OnNewOperator(sender, e);
            ReloadOperators();
            ShowOperatorMessage($"已删除「{row.Operator.Name}」", isError: false);
        });
    }

    // ─────────────────────── 辅助 ───────────────────────

    private static string[] PaperOptions() => ["32 列（58mm）", "48 列（80mm）"];

    private void RunOperator(Action action)
    {
        try
        {
            action();
        }
        catch (DomainException ex)
        {
            ShowOperatorMessage(ex.Message, isError: true);
        }
    }

    private void ShowSettingsMessage(string message, bool isError)
    {
        SettingsMessageText.Text = message;
        SettingsMessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        SettingsMessageText.Visibility = Visibility.Visible;
    }

    private void ShowOperatorMessage(string message, bool isError)
    {
        OperatorMessageText.Text = message;
        OperatorMessageText.Foreground = (Brush)FindResource(isError ? "Danger" : "Ok");
        OperatorMessageText.Visibility = Visibility.Visible;
    }

    private void HideOperatorMessage() => OperatorMessageText.Visibility = Visibility.Collapsed;

    /// <summary>操作员列表一行</summary>
    public sealed record OperatorRow(
        long Id,
        string Name,
        string RoleText,
        string PasswordText,
        string StatusText,
        Operator Operator);
}

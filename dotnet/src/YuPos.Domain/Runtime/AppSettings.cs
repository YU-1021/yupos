using System.Text.Json.Serialization;

namespace YuPos.Domain.Runtime;

/// <summary>
/// 应用设置（与旧版 <c>app.config.json</c> 同一份文件、同一套字段名）。
///
/// <para>
/// <b>为什么字段名必须与旧版一致</b>：重构期间新旧两版会并行跑一段时间，
/// 店主在旧版里改的店名应该立刻被新版读到，反之亦然。
/// 各读各的配置文件会出现"两边显示不同店名"这种荒唐情况。
/// </para>
///
/// <para>
/// <b>键名由属性上的 <see cref="JsonPropertyNameAttribute"/> 定死，不再手写映射</b>：
/// 这里曾经有两份 JSON 映射 —— <c>AppConfigFile</c> 走 <c>JsonSerializer</c>（camelCase），
/// <c>SettingsStore</c> 走一段手写的逐字段读写。两边对同一份数据用了不同的键名
/// （<c>wxPay</c> 与 <c>wxpay</c>、<c>appId</c> 与 <c>appid</c>），于是
/// 文件里长期并存两套键、而读只认其中一套 —— 谁先写谁赢，随写入顺序翻转。
/// 现在只有属性这一处定义：加一个设置项，读写自动一起跟上。
/// </para>
///
/// <para>
/// <b>读取必须宽容</b>：现场的配置文件可能是几个版本前写的 ——
/// 有已经被移除的字段（如 <c>pay.defaultMode</c>），也缺后来新增的字段
/// （如 <c>app.mode</c>）。多出来的键一律忽略，绝不允许因为多一个不认识的键就启动失败。
/// </para>
/// </summary>
public sealed class AppSettings
{
    public AppSection App { get; init; } = new();

    public ReceiptSection Receipt { get; init; } = new();

    public KitchenSection Kitchen { get; init; } = new();

    public PrinterSection Printer { get; init; } = new();

    public PaySection Pay { get; init; } = new();

    /// <summary>门店与运行模式</summary>
    public sealed class AppSection
    {
        public string ShopName { get; set; } = "大排档";

        public string ShopPhone { get; set; } = string.Empty;

        public string MachineNo { get; set; } = "01";

        /// <summary>
        /// 营业日切点（小时）：这个点**之前**的单算前一天。
        /// </summary>
        /// <remarks>
        /// 默认 5 点：大排档的夜宵做到一两点，按自然日分会把 01:30 那桌算进"第二天"，
        /// 凌晨结账看到的营业额只有一桌；单号也会在 0 点突然从 0001 重来。
        /// 见 <see cref="BizCalendar"/>。改这里不用改代码。
        /// </remarks>
        public int BizDayCutHour { get; set; } = BizCalendar.DefaultCutHour;

        /// <summary>单号前缀，实际单号 = 前缀 + yyyyMMdd + 4 位流水</summary>
        public string OrderNoPrefix { get; set; } = "Y";

        /// <summary>
        /// 运行模式，见 <see cref="AppMode"/>。这是生产/模拟的唯一开关。
        /// </summary>
        /// <remarks>
        /// <b>留空表示"配置里没写"</b>，此时由遗留开关（支付模拟 / 打印模拟）推断，
        /// 见 <see cref="Normalize"/>。不能在这里给 <c>"prod"</c> 当默认值 ——
        /// 那会让"没写"与"明确写了 prod"无法区分，
        /// 从旧版升级（老配置没有 mode 但开着模拟）就会一下子变成真扣款。
        /// </remarks>
        public string Mode { get; set; } = string.Empty;

        /// <summary>诊断/备份/模拟小票的输出目录；留空表示桌面下的 yupos-诊断</summary>
        public string OutputDir { get; set; } = string.Empty;

        /// <summary>
        /// 日志根目录；留空表示「输出目录\logs」。
        /// </summary>
        /// <remarks>
        /// 单独一项而不是直接跟着输出目录走：出问题时要拿到的是<b>日志</b>，
        /// 有人想把日志放到 D 盘或共享盘（系统盘坏了日志也没了），
        /// 但备份和模拟小票仍留在桌面上好找。
        /// <para>
        /// 目录之下按日期分文件夹，每天两个文件（<c>yupos.log</c> / <c>yupos-error.log</c>）。
        /// </para>
        /// </remarks>
        public string LogDir { get; set; } = string.Empty;

        /// <summary>
        /// 日志保留天数；<b>0 = 永不过期</b>（默认）。
        /// </summary>
        /// <remarks>
        /// 默认不删：店里一天也就几兆，一年一两百兆，真出纠纷时
        /// 去年的日志就是证据（"这单到底收没收钱"）。
        /// 磁盘紧张的机器可以填 30 / 90 之类，超过天数的日期文件夹在启动时清掉。
        /// </remarks>
        public int LogKeepDays { get; set; }

        /// <summary>
        /// 进入程序的店铺口令（scrypt 哈希，形如 <c>scrypt$salt$hash</c>）。
        /// 空 = 免口令，开机直接进入（单人小店常见）。
        /// </summary>
        /// <remarks>
        /// 放在配置里而不是数据库里：这是"这台机器谁能用"的问题，
        /// 与经营数据无关；换台机器各设各的也合理。
        /// </remarks>
        public string LoginPasswordHash { get; set; } = string.Empty;
    }

    /// <summary>顾客小票</summary>
    public sealed class ReceiptSection
    {
        public string Title { get; set; } = "消费小票";

        public string Footer { get; set; } = "谢谢光临，欢迎再次光临！";

        /// <summary>纸宽列数：58mm=32 / 80mm=48</summary>
        public int PaperCols { get; set; } = 32;

        public bool PrintTwoCopies { get; set; }
    }

    /// <summary>厨房单</summary>
    public sealed class KitchenSection
    {
        public int PaperCols { get; set; } = 32;

        /// <summary>菜品备注（少辣/免葱）是否打到厨房单上</summary>
        public bool PrintRemark { get; set; } = true;
    }

    /// <summary>打印机</summary>
    public sealed class PrinterSection
    {
        /// <summary>模拟打印：小票写成 txt 而不送真机</summary>
        public bool Simulate { get; set; }

        /// <summary>模拟输出目录；留空表示统一输出目录</summary>
        public string SimulateDir { get; set; } = string.Empty;

        /// <summary>
        /// 投递后是否去打印后台确认作业真的打完了。
        /// </summary>
        /// <remarks>
        /// <b>默认开</b>，而且只有它开着才可能给出"已出单（已确认）"这种结论。
        /// 关掉之后最多只能说"已提交，未能确认出纸" —— 因为
        /// <c>WritePrinter</c> 成功只代表打印后台收下了字节，不代表纸出来了。
        /// </remarks>
        public bool VerifyDelivery { get; set; } = true;

        /// <summary>确认送达最多等多久（毫秒）。排队正常时要等打印完，太短会全是"未确认"</summary>
        public int VerifyTimeoutMs { get; set; } = 2000;
    }

    /// <summary>收款</summary>
    public sealed class PaySection
    {
        /// <summary>缺少商户证书时撤销是否降级为人工处理（建议 true）</summary>
        public bool AllowReverseFallback { get; set; } = true;

        /// <summary>
        /// 微信支付配置。
        /// </summary>
        /// <remarks>
        /// <b>键名是小写 <c>wxpay</c>，不是 camelCase 的 <c>wxPay</c></b>：
        /// 旧版 Node 写的就是这个键，现场的 <c>app-config.json</c> 里已经有它。
        /// 改掉就等于"升级一次、微信支付配置全丢"，所以用标注钉死。
        /// </remarks>
        [JsonPropertyName("wxpay")]
        public WxPaySection WxPay
        {
            get => _wxPay;

            // 文件里写成 "wxpay": null 时反序列化会送一个 null 进来。
            // 反序列化不校验非空注解，放进来就是 Normalize() 里的 NRE ——
            // 界面上只会看到"程序出错了"，看不出是配置里一个 null 造成的。
            init => _wxPay = value ?? new WxPaySection();
        }

        private WxPaySection _wxPay = new();
    }

    /// <summary>
    /// 微信支付（APIv3 · 付款码支付 / 被扫）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么是 v3 而不是 v2</b>：v2 只对存量商户可用，新申请的商户号只给 v3。
    /// 这套程序是要发给别人用的，用 v2 等于对新用户关门。
    /// </para>
    /// <para>
    /// <b>为什么验签用「微信支付公钥」而不是平台证书</b>：平台证书要定时下载、轮换、缓存，
    /// 在单机 POS 上是一整套多余机制。公钥模式只需商户在后台下载一次公钥与公钥 ID，
    /// 填进来即可，永不过期。
    /// </para>
    /// <para>
    /// <b>证书序列号不让人手填</b>：它可以从 <see cref="MerchantCertFile"/> 这张证书里读出来。
    /// 少一个手填项就少一类"填错一位、报 SIGN_ERROR"的故障。
    /// </para>
    /// </remarks>
    public sealed class WxPaySection
    {
        /// <summary>启用微信收款</summary>
        public bool Enabled { get; set; }

        /// <summary>接口域名（一般不用改；排障时可指向本地假服务）</summary>
        public string ApiBase { get; set; } = "https://api.mch.weixin.qq.com";

        /// <summary>
        /// 微信支付 AppID（公众号或小程序的，不是商户号）。
        /// </summary>
        /// <remarks>
        /// <b>键名是小写 <c>appid</c></b>：同 <see cref="PaySection.WxPay"/>，
        /// 旧版就写这个键。<c>JsonSerializer</c> 默认会写成 <c>appId</c> ——
        /// 那样文件里会同时躺着一个读得到和一个读不到的键。
        /// </remarks>
        [JsonPropertyName("appid")]
        public string AppId { get; set; } = string.Empty;

        /// <summary>商户号（10 位数字，与 AppID 是绑定关系）</summary>
        public string MchId { get; set; } = string.Empty;

        /// <summary>
        /// 商户 API 证书文件名（相对 <c>%APPDATA%\yupos\cert</c>）。
        /// </summary>
        /// <remarks>
        /// 程序启动/保存设置时从这张证书里读出**证书序列号**放进请求头。
        /// 顺带用它读有效期，到期前在自检面板提示。
        /// </remarks>
        public string MerchantCertFile { get; set; } = "apiclient_cert.pem";

        /// <summary>商户 API 私钥文件名（相对 cert 目录）。每个请求都用它签名</summary>
        public string MerchantKeyFile { get; set; } = "apiclient_key.pem";

        /// <summary>
        /// APIv3 密钥（32 字节）。用于解密回调与敏感字段。
        /// </summary>
        /// <remarks>
        /// <b>仅供写入，界面永不回显</b>（回显用 <see cref="HasApiV3Key"/>）。
        /// 它和私钥是两样东西：私钥签名，密钥解密，缺一个都会在某个环节失败。
        /// </remarks>
        public string ApiV3Key { get; set; } = string.Empty;

        /// <summary>微信支付公钥 ID（形如 <c>PUB_KEY_ID_0114…</c>），与应答头的 serial 比对</summary>
        public string WeChatPayPublicKeyId { get; set; } = string.Empty;

        /// <summary>微信支付公钥文件名（相对 cert 目录）。用来验证微信的应答</summary>
        public string WeChatPayPublicKeyFile { get; set; } = "pub_key.pem";

        /// <summary>无真实商户号时走本地模拟（只在开发模式下生效）</summary>
        public bool Mock { get; set; }

        /// <summary>是否已配置 APIv3 密钥（用于界面回显，不泄露密钥本身）</summary>
        /// <remarks>
        /// <b>不写进配置</b>：它是从 <see cref="ApiV3Key"/> 算出来的派生值。
        /// 写进去既没用，又会在文件里多出一个"改不了、也不该看的"键。
        /// </remarks>
        [JsonIgnore]
        public bool HasApiV3Key => !string.IsNullOrWhiteSpace(ApiV3Key);
    }

    /// <summary>
    /// 归一化并存回派生字段。
    /// </summary>
    /// <remarks>
    /// 与旧版 <c>applyMode</c> 同义：模式是唯一开关，
    /// 支付模拟 / 支付启用 / 打印模拟三个字段全部由它派生。
    /// 只手改那三个字段会造成"以为在模拟、其实在真扣款"，所以每次加载后都要重算一遍。
    /// </remarks>
    public AppSettings Normalize()
    {
        // 营业日切点：越界值在这里就收敛（0~23 之外回落默认）。
        // 一个手抖写成的 25 会让"凌晨的单算哪天"变成另一套口径，
        // 而营业额、单号流水、对账区间全都跟着变 —— 界面上看不出任何异常。
        // 这条以前只在 SettingsStore 的手写读取里做，一旦读取改走反序列化就会漏掉，
        // 所以把它挪进 Normalize：凡是加载过的设置都必须经过这里。
        App.BizDayCutHour = BizCalendar.NormalizeCutHour(App.BizDayCutHour);

        var effects = AppMode.Derive(AppMode.Infer(App.Mode, Pay.WxPay.Mock, Printer.Simulate));

        App.Mode = effects.Mode;
        Pay.WxPay.Mock = effects.WxPayMock;
        Pay.WxPay.Enabled = effects.WxPayEnabled;
        Printer.Simulate = effects.PrinterSimulate;

        // 送达确认的等待上限：太小会全判"未确认"，太大则收款被拖住。
        // 配置可能被人手改成 0 或负值，这里夹到合理区间，
        // 免得"填错一个数字 → 每张小票都卡 0 毫秒 → 全部未确认"。
        Printer.VerifyTimeoutMs = Math.Clamp(Printer.VerifyTimeoutMs, 200, 10000);

        // 日志保留天数：负数是手改配置时的笔误，按"永不删除"处理；
        // 上限十年 —— 再大就等于永不删除，没必要留着溢出风险。
        App.LogKeepDays = App.LogKeepDays < 0 ? 0 : Math.Min(App.LogKeepDays, 3650);

        return this;
    }

    /// <summary>当前运行模式的派生结果</summary>
    public ModeEffects Effects() => AppMode.Derive(App.Mode);
}

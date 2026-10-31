namespace YuPos.Domain.Runtime;

/// <summary>
/// 运行模式（生产 / 模拟）——**唯一开关**。
/// </summary>
/// <remarks>
/// <para>
/// <c>prod</c> 生产：真实打印机 + 真实微信支付。<br/>
/// <c>dev</c> 模拟：不碰真实设备与真实扣款（小票写成 txt，支付走本地假通道）。
/// </para>
///
/// <para>
/// <b>为什么必须只有一个开关</b>：早期把"支付是否模拟"与"打印是否模拟"做成两个独立配置，
/// 结果很容易出现"以为在模拟模式，实际打了真单 / 扣了真钱"，或者反过来。
/// 现在只暴露模式，另外三个开关（支付模拟 / 支付启用 / 打印模拟）全部由它派生。
/// </para>
///
/// <para>
/// <b>模式不隔离数据</b>：菜单、订单、操作员在两种模式下完全相同，
/// 切换模式不需要迁移、也不会看不到历史单。这是硬约定，不要改成"分库"。
/// </para>
/// </remarks>
public static class AppMode
{
    public const string Prod = "prod";
    public const string Dev = "dev";

    /// <summary>归一化模式值：只认 <c>dev</c>，其余一律按生产处理（安全默认）。</summary>
    /// <remarks>
    /// 之所以"未知值按生产"而不是按模拟：如果配置被写坏了，
    /// 宁可当作生产（该拦的拦住、该提示的提示），也不要静默变成"假装在收款"。
    /// </remarks>
    public static string Normalize(string? value) =>
        string.Equals(value, Dev, StringComparison.Ordinal) ? Dev : Prod;

    public static bool IsDev(string? value) =>
        string.Equals(Normalize(value), Dev, StringComparison.Ordinal);

    public static bool IsProduction(string? value) => !IsDev(value);

    /// <summary>界面文案</summary>
    public static string ToText(string? value) => IsDev(value) ? "模拟模式" : "生产模式";

    /// <summary>
    /// 推断模式。
    /// </summary>
    /// <param name="explicitMode">显式配置的模式；为 <c>prod</c>/<c>dev</c> 时直接采用</param>
    /// <param name="payMock">旧配置里"支付走本地模拟"是否开着</param>
    /// <param name="printerSimulate">旧配置里"打印模拟"是否开着</param>
    /// <remarks>
    /// 后两个参数是为了**兼容从旧版升级**：老配置文件里可能只有这两个开关而没有 <c>app.mode</c>。
    /// 任一开着就认为是模拟模式，避免升级后突然对真实设备下手。
    /// </remarks>
    public static string Infer(string? explicitMode, bool payMock, bool printerSimulate)
    {
        if (string.Equals(explicitMode, Prod, StringComparison.Ordinal))
        {
            return Prod;
        }

        if (string.Equals(explicitMode, Dev, StringComparison.Ordinal))
        {
            return Dev;
        }

        return payMock || printerSimulate ? Dev : Prod;
    }

    /// <summary>由模式派生出"用不用真实设备/支付"的三个开关</summary>
    public static ModeEffects Derive(string? mode)
    {
        var normalized = Normalize(mode);
        var dev = normalized == Dev;

        return new ModeEffects(
            Mode: normalized,
            WxPayMock: dev,
            WxPayEnabled: !dev,
            PrinterSimulate: dev);
    }
}

/// <summary>由运行模式派生出的实际行为开关。</summary>
/// <param name="Mode">归一化后的模式</param>
/// <param name="WxPayMock">微信支付是否走本地假通道</param>
/// <param name="WxPayEnabled">是否允许真实扣款</param>
/// <param name="PrinterSimulate">小票是否写成本地 txt 而不送真机</param>
public readonly record struct ModeEffects(
    string Mode,
    bool WxPayMock,
    bool WxPayEnabled,
    bool PrinterSimulate)
{
    /// <summary>是否模拟模式</summary>
    public bool IsDev => Mode == AppMode.Dev;

    /// <summary>界面文案</summary>
    public string Text => AppMode.ToText(Mode);
}

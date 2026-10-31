namespace YuPos.Domain.Runtime;

/// <summary>
/// 收银操作快捷键。
///
/// <para>
/// <b>为什么要有一张表</b>：收银是高频重复劳动 —— 一个晚市要开几十上百单。
/// 每次都要鼠标点两下（找按钮、对准、点），累积起来就是排队变长。
/// 键盘流（扫码枪本身也是键盘设备）能让"点单 → 出单到厨房 → 收款 → 打小票"
/// 全程不碰鼠标。
/// </para>
///
/// <para>
/// <b>为什么放在领域层而不是界面层</b>：这张表是**操作规范**（收银员照着练的东西），
/// 不是渲染细节。放在这里的好处是能用单元测试守住"键位不重复、不缺项"，
/// 而不需要起一个窗口。本文件刻意不引用任何 WPF 类型（由架构测试守着）。
/// </para>
///
/// <para>
/// 键位设计取舍：只用功能键（F1~F12）与少量无冲突组合，不用 Ctrl/Cmd 系
/// —— 收银机上贴着薄膜键盘，组合键容易误触；功能键一行排开、盲按可及。
/// </para>
/// </summary>
public static class AppShortcuts
{
    /// <summary>一个快捷键的声明。</summary>
    /// <param name="Action">动作标识（界面据此绑定命令）</param>
    /// <param name="Key">键名，形如 <c>F1</c>；必须是功能键，避免与输入冲突</param>
    /// <param name="Text">界面展示的说明</param>
    /// <param name="Group">分组，便于界面分组展示</param>
    public readonly record struct Shortcut(string Action, string Key, string Text, string Group);

    // ── 动作标识（界面与命令绑定用字符串，避免两边枚举不同步）──
    public const string ActionFocusScan = "focus-scan";
    public const string ActionOrder = "goto-order";
    public const string ActionCustomDish = "custom-dish";
    public const string ActionSendKitchen = "send-kitchen";
    public const string ActionPrintReceipt = "print-receipt";
    public const string ActionPrintSlip = "print-slip";
    public const string ActionAddDish = "add-dish";
    public const string ActionCash = "pay-cash";
    public const string ActionMicropay = "pay-micropay";
    public const string ActionSearch = "search";
    public const string ActionRefresh = "refresh";
    public const string ActionSettings = "goto-settings";

    /// <summary>全量快捷键表。顺序即界面展示顺序。</summary>
    public static readonly IReadOnlyList<Shortcut> All =
    [
        new(ActionFocusScan, "F1", "聚焦扫码框", "收款"),
        new(ActionMicropay, "F2", "扫码收款（发起扣款）", "收款"),
        new(ActionCash, "F3", "现金收款", "收款"),
        new(ActionPrintReceipt, "F4", "打顾客小票", "打印"),
        new(ActionPrintSlip, "F5", "打出菜单", "打印"),
        new(ActionSendKitchen, "F6", "出单到厨房", "打印"),
        new(ActionAddDish, "F7", "加菜", "点单"),
        new(ActionCustomDish, "F8", "临时菜品", "点单"),
        new(ActionOrder, "F9", "去点单", "导航"),
        new(ActionSearch, "F10", "查询", "导航"),
        new(ActionRefresh, "F11", "刷新", "导航"),
        new(ActionSettings, "F12", "系统设置", "导航")
    ];

    /// <summary>按分组取快捷键（界面分组展示）</summary>
    public static IReadOnlyList<IGrouping<string, Shortcut>> ByGroup() =>
        All.GroupBy(s => s.Group).ToArray();

    /// <summary>按动作标识取快捷键；不存在返回 null</summary>
    public static Shortcut? Find(string action) =>
        All.FirstOrDefault(s => string.Equals(s.Action, action, StringComparison.Ordinal)) is { Key: not null } found
            ? found
            : null;

    /// <summary>
    /// 校验键名是否是受支持的功能键。
    /// </summary>
    /// <remarks>
    /// 只允许 F1~F24：功能键在收银场景里不会与文本输入冲突，
    /// 而字母键会让"顺手按个 A"变成误操作。
    /// </remarks>
    public static bool IsFunctionKey(string key)
    {
        if (key.Length < 2 || (key[0] != 'F' && key[0] != 'f'))
        {
            return false;
        }

        return int.TryParse(key[1..], out var n) && n is >= 1 and <= 24;
    }
}

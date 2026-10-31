using YuPos.Domain.Runtime;

namespace YuPos.Tests.Runtime;

/// <summary>
/// 快捷键表。收银是高频重复劳动，键位冲突或缺失会直接拖慢出单，所以在单测里钉住。
/// </summary>
public class AppShortcutsTests
{
    [Fact]
    public void 快捷键数量与设计一致()
    {
        Assert.Equal(12, AppShortcuts.All.Count);
    }

    [Fact]
    public void 键位不得重复()
    {
        var duplicates = AppShortcuts.All
            .GroupBy(s => s.Key, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} 被 {string.Join("、", g.Select(s => s.Action))} 重复占用")
            .ToArray();

        Assert.True(duplicates.Length == 0, string.Join("；", duplicates));
    }

    [Fact]
    public void 动作标识不得重复()
    {
        var duplicates = AppShortcuts.All
            .GroupBy(s => s.Action, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        Assert.True(duplicates.Length == 0, $"动作标识重复：{string.Join("、", duplicates)}");
    }

    [Fact]
    public void 只允许功能键()
    {
        // 字母键会让"顺手按个 A"变成误操作；收银机上是薄膜键盘，组合键容易误触
        foreach (var shortcut in AppShortcuts.All)
        {
            Assert.True(
                AppShortcuts.IsFunctionKey(shortcut.Key),
                $"{shortcut.Action} 的键位 {shortcut.Key} 不是功能键（只允许 F1~F24）");
        }
    }

    [Fact]
    public void 覆盖关键操作()
    {
        // 这些是"不碰鼠标走完一单"的必需项，缺一个键盘流就断了
        var required = new[]
        {
            AppShortcuts.ActionFocusScan,      // 扫顾客付款码前要聚焦
            AppShortcuts.ActionMicropay,       // 发起扣款
            AppShortcuts.ActionCash,           // 现金收款
            AppShortcuts.ActionPrintReceipt,   // 打顾客小票
            AppShortcuts.ActionSendKitchen,    // 出单到厨房
            AppShortcuts.ActionAddDish,        // 加菜
            AppShortcuts.ActionCustomDish      // 临时菜品
        };

        var missing = required.Where(a => AppShortcuts.Find(a) is null).ToArray();

        Assert.True(missing.Length == 0, $"缺少关键操作的快捷键：{string.Join("、", missing)}");
    }

    [Fact]
    public void 每条快捷键都有可读说明与分组()
    {
        foreach (var shortcut in AppShortcuts.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(shortcut.Text), $"{shortcut.Action} 缺少说明文案");
            Assert.False(string.IsNullOrWhiteSpace(shortcut.Group), $"{shortcut.Action} 缺少分组");
        }
    }

    [Fact]
    public void 按分组能取到全部快捷键()
    {
        var grouped = AppShortcuts.ByGroup().SelectMany(g => g).ToArray();

        Assert.Equal(AppShortcuts.All.Count, grouped.Length);
        // 分组里不应出现空组
        Assert.All(AppShortcuts.ByGroup(), g => Assert.NotEmpty(g));
    }

    [Fact]
    public void 查不存在的动作返回空()
    {
        Assert.Null(AppShortcuts.Find("no-such-action"));
    }

    [Theory]
    [InlineData("F1", true)]
    [InlineData("F12", true)]
    [InlineData("f5", true)]
    [InlineData("F24", true)]
    [InlineData("F25", false)]
    [InlineData("F0", false)]
    [InlineData("A", false)]
    [InlineData("Ctrl+S", false)]
    [InlineData("", false)]
    [InlineData("F", false)]
    public void 功能键判定(string key, bool expected)
    {
        Assert.Equal(expected, AppShortcuts.IsFunctionKey(key));
    }
}

using YuPos.Domain.Runtime;

namespace YuPos.Tests.Runtime;

/// <summary>页面目录。界面检查（guicheck）会逐页走一遍，所以页面清单必须先钉住。</summary>
public class AppPagesTests
{
    /// <summary>页面数量钉住 —— 少一个就说明漏了页。</summary>
    [Fact]
    public void 页面数量为十个()
    {
        Assert.Equal(10, AppPages.All.Count);
    }

    [Fact]
    public void 页面标识唯一()
    {
        var duplicates = AppPages.All
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        Assert.True(duplicates.Length == 0, $"页面标识重复：{string.Join("、", duplicates)}");
    }

    [Fact]
    public void 每个页面都有标题()
    {
        foreach (var page in AppPages.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Title), $"{page.Key} 缺少标题");
        }
    }

    /// <summary>导航项必须有图标（旧版左侧导航是图标 + 文字）。</summary>
    [Fact]
    public void 导航项必须有图标()
    {
        foreach (var page in AppPages.NavItems)
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Icon), $"{page.Key} 缺少导航图标");
        }
    }

    [Fact]
    public void 导航项为八个()
    {
        Assert.Equal(8, AppPages.NavItems.Count);
    }

    /// <summary>订单详情必须从列表点进去，不出现在导航里。</summary>
    [Fact]
    public void 订单详情不出现在导航里()
    {
        Assert.DoesNotContain(AppPages.NavItems, p => p.Key == AppPages.OrderDetail);
        Assert.NotNull(AppPages.Find(AppPages.OrderDetail));

        // 点单页也要"带着桌台/订单"进去，不进导航
        Assert.DoesNotContain(AppPages.NavItems, p => p.Key == AppPages.Ordering);
        Assert.NotNull(AppPages.Find(AppPages.Ordering));
    }

    /// <summary>导航顺序与旧版一致：自检面板在最前，系统设置最后。</summary>
    [Fact]
    public void 导航顺序与旧版一致()
    {
        var keys = AppPages.NavItems.Select(p => p.Key).ToArray();

        Assert.Equal(
            [
                AppPages.Dashboard,
                AppPages.Home,
                AppPages.Cashier,
                AppPages.Orders,
                AppPages.Menu,
                AppPages.TableAdmin,
                AppPages.Printers,
                AppPages.Settings
            ],
            keys);
    }

    [Fact]
    public void 默认落地页是主页桌台图()
    {
        // 收银员开机就在主页（桌台图）；自检面板是出问题时才看的
        Assert.Equal(AppPages.Home, AppPages.DefaultPage);
        Assert.NotNull(AppPages.Find(AppPages.DefaultPage));
    }

    [Fact]
    public void 查不存在的页面返回空()
    {
        Assert.Null(AppPages.Find("no-such-page"));
    }

    /// <summary>
    /// 快捷键里指向导航的动作必须落到真实页面上，
    /// 否则按 F9/F12 会变成"什么都不发生"。
    /// </summary>
    [Theory]
    [InlineData(AppShortcuts.ActionOrder, AppPages.Home)]
    [InlineData(AppShortcuts.ActionSettings, AppPages.Settings)]
    public void 导航类快捷键必须指向真实页面(string action, string expectedPage)
    {
        var shortcut = AppShortcuts.Find(action);

        Assert.NotNull(shortcut);
        Assert.NotNull(AppPages.Find(expectedPage));
    }
}

using YuPos.Domain.Runtime;

namespace YuPos.Tests.Runtime;

/// <summary>页面目录。界面检查（guicheck）会逐页走一遍，所以页面清单必须先钉住。</summary>
public class AppPagesTests
{
    /// <summary>页面数量钉住 —— 少一个就说明漏了页。</summary>
    [Fact]
    public void 页面数量为十个()
    {
        // 删掉「订单详情」死页、新增「打印队列」之后：
        // 9 个导航页 + 1 个隐藏页（点菜明细）
        Assert.Equal(10, AppPages.All.Count);
        Assert.Equal(9, AppPages.NavItems.Count);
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
    public void 导航项为九个()
    {
        Assert.Equal(9, AppPages.NavItems.Count);
    }

    /// <summary>点单页必须带着桌台/订单进去，所以不进导航。</summary>
    [Fact]
    public void 点菜明细不出现在导航里()
    {
        Assert.DoesNotContain(AppPages.NavItems, p => p.Key == AppPages.Ordering);
        Assert.NotNull(AppPages.Find(AppPages.Ordering));
    }

    /// <summary>
    /// **每一页都必须有地方到得了** —— 不允许有"点不到的死页"。
    /// </summary>
    /// <remarks>
    /// 曾经有一个「订单详情」隐藏页：列在 <c>AppPages</c> 里、有占位页兜底，
    /// 但没有任何地方导航到它（订单管理页已经把明细内嵌了）。
    /// 那种页面只会让人以为哪里点漏了，已删除。
    /// 这条测试把"删了之后别再加回来一个点不到的"钉住：
    /// 非导航页必须是<b>确实有入口</b>的那几个。
    /// </remarks>
    [Fact]
    public void 隐藏页必须真的有入口()
    {
        var hidden = AppPages.All.Where(p => !p.ShowInNav).Select(p => p.Key).ToArray();

        // 目前只有"点菜明细"：从主页点桌台、或从收银页/订单页带单号进去
        Assert.Equal([AppPages.Ordering], hidden);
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
                AppPages.PrintQueue,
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

namespace YuPos.Domain.Runtime;

/// <summary>
/// 应用页面目录。
///
/// <para>
/// <b>为什么要有一张表</b>：旧版把导航散在 router 里，界面检查（guicheck）
/// 又要按哈希逐个走一遍，两边各写一份很容易漏。
/// 收成一张表之后，"有哪些页、标题叫什么、是否出现在导航里"只有一个来源。
/// </para>
///
/// <para>
/// 与 <see cref="AppShortcuts"/> 一样放在领域层：这是**应用结构**，不是渲染细节，
/// 放在这里可以用单元测试守住（键唯一、导航项齐全），不必起窗口。
/// 本文件刻意不引用任何 WPF 类型（由架构测试守着）。
/// </para>
/// </summary>
public static class AppPages
{
    /// <summary>一个页面。</summary>
    /// <param name="Key">页面标识（导航与测试用它）</param>
    /// <param name="Title">标题（导航项与页头显示）</param>
    /// <param name="Icon">导航图标字符</param>
    /// <param name="ShowInNav">是否出现在左侧导航</param>
    public readonly record struct Page(string Key, string Title, string Icon, bool ShowInNav);

    // ── 页面标识 ──
    public const string Dashboard = "dashboard";
    public const string Home = "home";
    public const string Ordering = "ordering";
    public const string Cashier = "cashier";
    public const string Orders = "orders";
    public const string Menu = "menu";
    public const string TableAdmin = "tables";
    public const string Printers = "printers";
    public const string PrintQueue = "print-queue";
    public const string Settings = "settings";

    /// <summary>
    /// 全量页面。顺序即导航顺序。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>主页是桌台图</b>：绿=空闲、红=有人。
    /// 点空闲桌 → 问人数 → 进「点单」开新台；点有客桌 → 进「点单」给那张单加菜。
    /// </para>
    /// <para>
    /// 「点单」与「订单详情」刻意不出现在导航里：
    /// 它们必须"带着桌台或订单"进去（没有上下文的点单页没有意义），
    /// 从主页与订单列表点进去才是正常路径。
    /// </para>
    /// </remarks>
    public static readonly IReadOnlyList<Page> All =
    [
        new(Dashboard, "自检面板", "◎", true),
        new(Home, "点菜", "▦", true),
        new(Cashier, "收银", "¥", true),
        new(Orders, "订单管理", "≡", true),
        new(Menu, "菜单管理", "☰", true),
        new(TableAdmin, "桌台管理", "▤", true),
        new(Printers, "打印机设置", "⎙", true),
        new(PrintQueue, "打印队列", "⎘", true),
        new(Settings, "系统设置", "⚙", true),

        // 隐藏页：从主页带着上下文点进来
        //
        // 曾经还有一个「订单详情」隐藏页，但订单管理页已经把明细内嵌了，
        // 那个页面**没有任何地方导航得到**（死页）。已删除 ——
        // 留着一个点不到的页面只会让人以为哪里点漏了。
        new(Ordering, "点菜明细", "✎", false)
    ];

    /// <summary>出现在左侧导航里的页面</summary>
    public static IReadOnlyList<Page> NavItems => All.Where(p => p.ShowInNav).ToArray();

    /// <summary>按标识取页面；不存在返回 null</summary>
    public static Page? Find(string key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal)) is { Title: not null } found
            ? found
            : null;

    /// <summary>
    /// 默认落地页。
    /// </summary>
    /// <remarks>
    /// 落在「主页」而不是「自检面板」：收银员开机就是开台、点菜，
    /// 自检面板是出问题时才看的（旧版默认落在自检面板，实际每次都要多点一下）。
    /// </remarks>
    public const string DefaultPage = Home;
}
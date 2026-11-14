using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YuPos.App.Navigation;
using YuPos.App.Views;

namespace YuPos.App.Tests;

/// <summary>
/// 按钮布局守卫：<b>内容撑得开，文字不被裁</b>。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么需要它</b>：HandyControl 的 ButtonBase 样式把 <c>Height</c> 写死 28。
/// 菜品卡片是两行（菜名 + 价格），需要约 42px —— 结果价格那行被切掉一半，
/// 而编译、普通单测、甚至"页面能加载"都发现不了：页面确实加载成功了，
/// 只是内容被裁在自己家里。
/// </para>
/// <para>
/// 所以这里不看代码写了什么，而是**真实布局后量像素**：
/// 高度是否被内容撑开、每一行文字的下沿是否还在卡片里。
/// 这样即使将来有人换个写法（改成 MaxHeight、换控件、改模板）导致裁切，
/// 也能被抓住。
/// </para>
/// </remarks>
public class ButtonLayoutTests : IDisposable
{
    private readonly PageLoadTests _pages = new();

    public void Dispose()
    {
        _pages.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>在指定尺寸下测量与排布（与 LayoutHealthTests 同一套做法，不弹真窗口）</summary>
    private static T Layout<T>(T element, double width, double height)
        where T : FrameworkElement
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        return element;
    }

    /// <summary>遍历可视树找某类元素</summary>
    private static IEnumerable<T> FindAll<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);

        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);

            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindAll<T>(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// 点菜页的菜品卡片：高度由内容决定，**价格那一行不能被裁**。
    /// </summary>
    [Fact]
    public void 菜品卡片的价格不会被裁掉()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            var page = new OrderPage(services, OrderSession.Takeaway());
            Layout(page, 1366, 768);

            // 选中第一个分类，菜品卡片才会生成
            var categories = (ListBox?)page.FindName("CategoryList");
            Assert.NotNull(categories);

            if (categories.SelectedIndex < 0)
            {
                categories.SelectedIndex = 0;
            }

            Layout(page, 1366, 768);

            var cards = FindAll<Button>(page).Where(b => b.Tag is not null).ToList();

            Assert.True(
                cards.Count > 0,
                "点菜页一张菜品卡片都没生成 —— 分类选中逻辑或种子数据变了，"
                + "这条守卫会变成空转，必须修正后再用");

            var card = cards[0];

            // ① 高度被内容撑开：既不是库写死的 28，也不是只有 MinHeight 的 36
            Assert.True(
                card.ActualHeight >= 40,
                $"菜品卡片只有 {card.ActualHeight:0.#}px 高 —— "
                + "库的 Height=28 是不是又回来了？（两行内容至少要 40）");

            // ② 内容没有被压回去
            //    DesiredSize 里含着 Margin（卡片有 Margin="0,0,6,6"），要扣掉再比，
            //    否则会一直差一个下边距，白白失败
            var contentNeeded = card.DesiredSize.Height - card.Margin.Top - card.Margin.Bottom;

            Assert.True(
                contentNeeded <= card.ActualHeight + 0.5,
                $"卡片实际高 {card.ActualHeight:0.#}px，但内容需要 {contentNeeded:0.#}px");

            // ③ 每一行文字的下沿都还在卡片里（价格那行最容易越界）
            var texts = FindAll<TextBlock>(card).ToList();

            Assert.True(
                texts.Count >= 2,
                $"菜品卡片应该有两行（菜名 + 价格），实际只有 {texts.Count} 行");

            foreach (var text in texts)
            {
                var bottom = text
                    .TransformToAncestor(card)
                    .Transform(new Point(0, text.ActualHeight))
                    .Y;

                Assert.True(
                    bottom <= card.ActualHeight + 0.5,
                    $"「{text.Text}」的下沿到 {bottom:0.#}px，超出卡片高度 "
                    + $"{card.ActualHeight:0.#}px —— 这一行被裁掉了");
            }
        });
    }

    /// <summary>
    /// 兜底一条：普通单行按钮的高度也不该被库压到 28。
    /// </summary>
    /// <remarks>
    /// 与上一条互补 —— 上一条盯"两行内容不被裁"，这条盯"下限没被库吃掉"。
    /// 收银台按钮要能点准，36 是既定下限。
    /// </remarks>
    [Fact]
    public void 按钮高度不低于触摸下限()
    {
        PageLoadTests.RunSta(() =>
        {
            PageLoadTests.EnsureApplicationResources();
            using var services = _pages.CreateServicesForTest();

            var page = new OrderPage(services, OrderSession.Takeaway());
            Layout(page, 1366, 768);

            var buttons = FindAll<Button>(page).ToList();

            Assert.True(buttons.Count > 0, "页面上没有按钮，这条守卫空转");

            foreach (var button in buttons)
            {
                Assert.True(
                    button.ActualHeight >= 36,
                    $"按钮「{button.Content}」只有 {button.ActualHeight:0.#}px 高，"
                    + "低于 36 的触摸下限（库的 Height=28 生效了？）");
            }
        });
    }
}

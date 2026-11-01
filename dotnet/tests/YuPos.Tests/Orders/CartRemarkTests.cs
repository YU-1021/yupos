using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 下单时的菜品备注（少辣 / 免葱）。
///
/// <para>
/// 备注改成<b>点菜时手输</b>（用户要求"菜品的默认备注也不需要，
/// 只需要在点菜页面可以手动输入备注"）：菜单里不再存默认备注 ——
/// 同一道菜这桌要少辣、那桌不要，默认值反而容易让人忘了改。
/// </para>
///
/// <para>
/// 另一条同样重要：备注要能<b>一路传到订单明细</b>，
/// 否则厨房单上印不出"少辣"，厨师就按默认做了。
/// </para>
/// </summary>
public class CartRemarkTests
{
    private static Dish Dish(string name = "小炒肉", long priceCent = 2800) => new()
    {
        Id = 1,
        CategoryId = 1,
        Name = name,
        PriceCent = priceCent,
        Unit = "份",
        IsEnabled = true,
        PrintKitchen = true
    };

    [Fact]
    public void 加菜时可以直接带备注()
    {
        var cart = new DraftCart();
        cart.AddDish(Dish(), qty: 1, remark: "少辣", categoryName: "热菜");

        Assert.Equal("少辣", cart.Lines[0].Remark);
        Assert.Equal("少辣", cart.ToOrderItems()[0].Remark);
    }

    [Fact]
    public void 事后可以补备注()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(Dish(), qty: 1, categoryName: "热菜");

        Assert.Null(line.Remark);

        cart.SetLineRemark(line.LineId, "免葱");

        Assert.Equal("免葱", cart.Lines[0].Remark);
        Assert.Equal("免葱", cart.ToOrderItems()[0].Remark);
    }

    [Fact]
    public void 备注留空表示清除()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(Dish(), qty: 1, remark: "少辣", categoryName: "热菜");

        cart.SetLineRemark(line.LineId, "");
        Assert.Null(cart.Lines[0].Remark);

        cart.SetLineRemark(line.LineId, "   ");
        Assert.Null(cart.Lines[0].Remark);

        // 首尾空格会被去掉：备注是给人看的，两头空白没意义
        cart.SetLineRemark(line.LineId, "  免葱  ");
        Assert.Equal("免葱", cart.Lines[0].Remark);
    }

    /// <summary>改备注只改那一行，不影响数量。</summary>
    [Fact]
    public void 改备注只改那一行且不动数量()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(Dish(), qty: 2, categoryName: "热菜");

        Assert.Null(line.Remark);

        cart.SetLineRemark(line.LineId, "一份少辣一份免葱");

        Assert.Equal("一份少辣一份免葱", cart.Lines[0].Remark);
        Assert.Equal(2, cart.Lines[0].Qty);
    }

    [Fact]
    public void 不存在的行改备注会报错()
    {
        var cart = new DraftCart();

        Assert.Throws<YuPos.Domain.DomainNotFoundException>(() => cart.SetLineRemark(999, "少辣"));
    }

    /// <summary>
    /// 备注是**一道菜一条**（同一样菜只有一行）。
    /// </summary>
    /// <remarks>
    /// 一份少辣一份免葱这类要求由店家在那一条备注里写清楚，程序不拆行 ——
    /// 拆行会连带拆纸，厨房收到一堆"同一样菜"的纸反而更容易做错。
    /// </remarks>
    [Fact]
    public void 同一样菜只有一条备注()
    {
        var cart = new DraftCart();
        var line = cart.AddDish(Dish(), qty: 1, remark: "少辣", categoryName: "热菜");

        // 再点一次同一样菜：合并到同一行，备注不动
        cart.AddDish(Dish(), qty: 1, categoryName: "热菜");

        Assert.Single(cart.Lines);
        Assert.Equal(2, cart.Lines[0].Qty);
        Assert.Equal("少辣", cart.Lines[0].Remark);
        Assert.Equal(line.LineId, cart.Lines[0].LineId);
    }
}

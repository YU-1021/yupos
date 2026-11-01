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

    /// <summary>
    /// 改完备注**不与其他行合并**，哪怕改成与另一行一模一样。
    /// </summary>
    /// <remarks>
    /// 合并会让人"刚改的那行不见了"，收银台上这是惊吓不是便利。
    /// 明细本来就是逐行落库的，两行不影响账。
    /// </remarks>
    [Fact]
    public void 改完备注不合并到同菜同备注的另一行()
    {
        var cart = new DraftCart();
        var first = cart.AddDish(Dish(), qty: 1, remark: "少辣", categoryName: "热菜");
        var second = cart.AddDish(Dish(), qty: 2, categoryName: "热菜");

        // 把第二行的备注改成与第一行相同
        cart.SetLineRemark(second.LineId, "少辣");

        Assert.Equal(2, cart.Lines.Count);
        Assert.Equal(3, cart.TotalQty);
        Assert.Contains(cart.Lines, l => l.LineId == first.LineId);
        Assert.Contains(cart.Lines, l => l.LineId == second.LineId);
    }

    [Fact]
    public void 不存在的行改备注会报错()
    {
        var cart = new DraftCart();

        Assert.Throws<YuPos.Domain.DomainNotFoundException>(() => cart.SetLineRemark(999, "少辣"));
    }

    /// <summary>备注是菜品级的，清掉备注后同菜的另一份仍能单独存在。</summary>
    [Fact]
    public void 清除备注后仍算独立的一行()
    {
        var cart = new DraftCart();
        var a = cart.AddDish(Dish(), qty: 1, remark: "少辣", categoryName: "热菜");
        var b = cart.AddDish(Dish(), qty: 1, remark: "免葱", categoryName: "热菜");

        Assert.Equal(2, cart.Lines.Count);

        cart.SetLineRemark(b.LineId, null);

        Assert.Equal(2, cart.Lines.Count);
        Assert.Null(cart.Lines.First(l => l.LineId == b.LineId).Remark);
        Assert.Equal("少辣", cart.Lines.First(l => l.LineId == a.LineId).Remark);
    }
}

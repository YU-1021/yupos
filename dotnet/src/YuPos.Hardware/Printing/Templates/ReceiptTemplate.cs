using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>
/// 消费小票的打印输入。
/// </summary>
/// <param name="ShopName">店铺名称</param>
/// <param name="ShopPhone">门店电话，可空（空则不打印该行）</param>
/// <param name="PaperCols">纸宽列数：58mm=32 / 80mm=48</param>
/// <param name="Order">订单（开台时间取 created_at，结单时间取 paid_at）</param>
/// <param name="Items">明细（已算好有效数量/金额）</param>
/// <param name="PaidCent">实收金额（分）</param>
/// <param name="Footer">页脚，可空</param>
public sealed record ReceiptPrintData(
    string ShopName,
    string? ShopPhone,
    int PaperCols,
    Order Order,
    IReadOnlyList<OrderLine> Items,
    long PaidCent,
    string? Footer);

/// <summary>
/// 消费小票（结算后自动打印，给顾客带走）。
///
/// <para><b>格式（用户 2026-11-01 指定）</b>：</para>
/// <code>
///           店铺名称
///           消费小票
/// --------------------------------
/// 台号：6 号桌
/// 人数：3 人
/// 单号：Y20261101-0001
/// 开台时间：2026-11-01 19:00:00
/// 结单时间：2026-11-01 20:00:00
/// --------------------------------
/// 名称          单价   数量    金额
/// 小炒肉       28.00    2份   56.00
/// --------------------------------
/// 金额合计                   184.00
/// 实收金额                   184.00
/// </code>
///
/// <para>
/// <b>数量必须带单位</b>（2份 / 1斤 / 3瓶）：大排档有按斤卖的菜，
/// 只写"2"顾客看不懂是两斤还是两份。单位取下单时的快照
/// （<c>order_item.unit</c>），不是实时查菜品 —— 菜品单位改了，历史小票不该变。
/// </para>
///
/// <para>
/// <b>刻意不印的东西</b>：操作员（收银员是谁库里记着，小票是给顾客的）、
/// "上菜后请核对""请在此处撕取"这类占纸的废话。
/// </para>
/// </summary>
public static class ReceiptTemplate
{
    /// <summary>渲染纯文本小票（供模拟打印与测试断言）</summary>
    public static string RenderText(ReceiptPrintData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var order = data.Order;
        var lines = new List<string>();

        // ── 抬头：店铺名称 + 消费小票 ──
        lines.Add(TextLayout.CenterLeft(data.ShopName, cols));
        if (!string.IsNullOrWhiteSpace(data.ShopPhone))
        {
            lines.Add(TextLayout.CenterLeft($"电话：{data.ShopPhone}", cols));
        }

        lines.Add(TextLayout.CenterLeft("消费小票", cols));
        lines.Add(TextLayout.Divider(cols));

        // ── 单据信息：台号、人数、单号、开台时间、结单时间 ──
        lines.Add($"台号：{TableNumber.Display(order.TableNo)}");
        if (order.PeopleCount > 0)
        {
            lines.Add($"人数：{order.PeopleCount} 人");
        }

        lines.Add($"单号：{order.OrderNo}");
        lines.Add($"开台时间：{order.CreatedAt}");
        lines.Add($"结单时间：{order.PaidAt ?? order.CreatedAt}");
        lines.Add(TextLayout.Divider(cols));

        // ── 明细：名称 / 单价 / 数量（带单位）/ 金额 ──
        lines.Add(TextLayout.FourCols("名称", "单价", "数量", "金额", cols));

        var totalCent = 0L;
        foreach (var item in data.Items)
        {
            // 退光的菜不上小票：客人看到的就是实际要付的钱
            if (item.EffectiveQty <= 0)
            {
                continue;
            }

            totalCent += item.EffectiveAmountCent;

            lines.Add(TextLayout.FourCols(
                item.DishName,
                Money.ToYuanText(item.PriceCent),
                $"{item.EffectiveQty}{item.Unit}",
                Money.ToYuanText(item.EffectiveAmountCent),
                cols));
        }

        lines.Add(TextLayout.Divider(cols));

        // ── 合计与实收 ──
        lines.Add(TextLayout.TwoCols("金额合计", Money.ToYuanWithSymbol(totalCent), cols));

        // 实收：正常等于应收；折扣或部分收款时才是别的数，两者都印出来最清楚
        var paidCent = data.PaidCent > 0 ? data.PaidCent : totalCent;
        lines.Add(TextLayout.TwoCols("实收金额", Money.ToYuanWithSymbol(paidCent), cols));

        if (!string.IsNullOrWhiteSpace(data.Footer))
        {
            lines.Add(string.Empty);
            lines.Add(TextLayout.CenterLeft(data.Footer, cols));
        }

        return string.Join('\n', lines);
    }

    /// <summary>构建 ESC/POS 字节流（切纸后交给顾客）</summary>
    public static byte[] BuildBuffer(ReceiptPrintData data, int cutMode = 0)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var text = RenderText(data);
        var builder = new EscPosBuilder(cols);

        builder.Blank(1);

        var lines = TextLayout.SplitLines(text);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();

            // 抬头两行放大居中：店铺名最大，其次"消费小票"
            if (i == 0 && line.Length > 0)
            {
                builder.Text(line, TextAlign.Center, size: 0x11, boldOn: true);
            }
            else if (i == 1 && line.Length > 0)
            {
                builder.Text(line, TextAlign.Center, size: 0x01);
            }
            else
            {
                builder.Text(line);
            }
        }

        builder.Blank(2);

        // 单号条码：便于事后扫码返查这一单
        if (!string.IsNullOrEmpty(data.Order.OrderNo))
        {
            builder.Barcode(data.Order.OrderNo, height: 50);
        }

        builder.Blank(2);
        builder.Cut(cutMode);
        return builder.Build();
    }
}

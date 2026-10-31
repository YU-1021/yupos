using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>
/// 顾客小票的打印输入。
/// </summary>
/// <param name="ShopName">店名</param>
/// <param name="ShopPhone">门店电话，可空</param>
/// <param name="Title">小票抬头</param>
/// <param name="Footer">页脚</param>
/// <param name="PaperCols">纸宽列数（58mm=32 / 80mm=48）</param>
/// <param name="Reprint">是否补打（会多一行标记）</param>
/// <param name="Order">订单</param>
/// <param name="Items">**已算好有效数量/金额**的明细</param>
/// <param name="Payments">支付流水</param>
public sealed record ReceiptPrintData(
    string ShopName,
    string? ShopPhone,
    string Title,
    string Footer,
    int PaperCols,
    bool Reprint,
    Order Order,
    IReadOnlyList<OrderLine> Items,
    IReadOnlyList<PayTransaction> Payments);

/// <summary>
/// 顾客小票（整合版）——**结算后**打印，带单价、合计、支付方式，给顾客带走。
///
/// <para>
/// <b>关键点</b>：这是最终版。退掉的菜不计入、加菜计入，
/// 数量与金额都按"有效数量"呈现，客人看到的就是实际要付的钱。
/// 与库里保留的 NORMAL/ADD/VOID 留痕结构完全解耦 ——
/// 客人不需要知道这道菜是"加了又退"还是"从来没点"。
/// </para>
///
/// <para>
/// <b>不打印操作员</b>：收银员是谁已经记在数据库里，小票是给顾客的，
/// 印个"收银 收银员"纯属占纸。
/// </para>
/// </summary>
public static class ReceiptTemplate
{
    /// <summary>渲染纯文本小票（供系统打印兜底与测试断言）</summary>
    public static string RenderText(ReceiptPrintData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var order = data.Order;
        var lines = new List<string>();

        lines.Add(TextLayout.CenterLeft(data.ShopName, cols));
        if (!string.IsNullOrWhiteSpace(data.ShopPhone))
        {
            lines.Add(TextLayout.CenterLeft($"电话：{data.ShopPhone}", cols));
        }

        lines.Add(TextLayout.CenterLeft(string.IsNullOrWhiteSpace(data.Title) ? "消费小票" : data.Title, cols));
        lines.Add(TextLayout.Divider(cols));

        lines.Add(TextLayout.TwoCols("单号", order.OrderNo, cols));
        lines.Add(TextLayout.TwoCols("桌号", TableNumber.Display(order.TableNo), cols));
        if (order.PeopleCount > 0)
        {
            lines.Add(TextLayout.TwoCols("人数", $"{order.PeopleCount} 人", cols));
        }

        lines.Add(TextLayout.TwoCols("时间", order.PaidAt ?? order.CreatedAt, cols));
        if (data.Reprint)
        {
            lines.Add(TextLayout.CenterLeft("*** 补打小票 ***", cols));
        }

        lines.Add(TextLayout.Divider(cols));
        lines.Add(TextLayout.ThreeCols("菜品", "数量", "金额", cols));
        lines.Add(TextLayout.Divider(cols));

        var totalQty = 0L;
        var totalCent = 0L;
        foreach (var item in data.Items)
        {
            // 有效数量为 0 的行（退光的菜）不上小票
            if (item.EffectiveQty <= 0)
            {
                continue;
            }

            totalQty += item.EffectiveQty;
            totalCent += item.EffectiveAmountCent;

            lines.Add(TextLayout.ThreeCols(
                item.DishName,
                item.EffectiveQty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Money.ToYuanText(item.EffectiveAmountCent),
                cols));

            if (!string.IsNullOrEmpty(item.Remark))
            {
                lines.Add($"  备注：{item.Remark}");
            }
        }

        lines.Add(TextLayout.Divider(cols));
        lines.Add(TextLayout.TwoCols(
            "合计件数",
            totalQty.ToString(System.Globalization.CultureInfo.InvariantCulture),
            cols));
        lines.Add(TextLayout.TwoCols("应收合计", Money.ToYuanWithSymbol(totalCent), cols));

        if (data.Payments.Count > 0)
        {
            lines.Add(TextLayout.Divider(cols));
            foreach (var payment in data.Payments)
            {
                lines.Add(TextLayout.TwoCols(
                    PayMethodText.Of(payment.Method),
                    Money.ToYuanWithSymbol(payment.AmountCent),
                    cols));
            }
        }
        else if (!string.IsNullOrEmpty(order.PayMethod))
        {
            lines.Add(TextLayout.Divider(cols));
            lines.Add(TextLayout.TwoCols(
                PayMethodText.Of(order.PayMethod),
                Money.ToYuanWithSymbol(totalCent),
                cols));
        }

        lines.Add(TextLayout.Divider(cols));
        if (!string.IsNullOrWhiteSpace(order.Remark))
        {
            lines.Add($"整单备注：{order.Remark}");
        }

        lines.Add(string.Empty);
        lines.Add(TextLayout.CenterLeft(
            string.IsNullOrWhiteSpace(data.Footer) ? "谢谢光临，欢迎再次光临！" : data.Footer,
            cols));

        return string.Join('\n', lines);
    }

    /// <summary>构建 ESC/POS 字节流</summary>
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
            var line = lines[i];

            // 标题区（前 3 行）放大居中：店名用双倍字号，其余两行仅居中
            if (i < 3 && line.Trim().Length > 0)
            {
                builder.Text(line, TextAlign.Center, size: i == 0 ? (byte)0x11 : (byte)0x00, boldOn: i == 0);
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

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
/// <param name="Title">抬头第二行（默认「消费小票」）</param>
public sealed record ReceiptPrintData(
    string ShopName,
    string? ShopPhone,
    int PaperCols,
    Order Order,
    IReadOnlyList<OrderLine> Items,
    long PaidCent,
    string? Footer,
    string Title = ReceiptTemplate.DefaultTitle);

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
    /// <summary>默认抬头（设置里没填时用它）</summary>
    public const string DefaultTitle = "消费小票";

    /// <summary>渲染纯文本小票（供模拟打印与测试断言）</summary>
    public static string RenderText(ReceiptPrintData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var order = data.Order;
        var lines = new List<string>();

        // ── 抬头：店铺名称 + 小票标题（可在设置里改：消费小票 / 结账单 / 预结单…） ──
        lines.Add(TextLayout.CenterLeft(data.ShopName, cols));
        if (!string.IsNullOrWhiteSpace(data.ShopPhone))
        {
            lines.Add(TextLayout.CenterLeft($"电话：{data.ShopPhone}", cols));
        }

        lines.Add(TextLayout.CenterLeft(
            string.IsNullOrWhiteSpace(data.Title) ? DefaultTitle : data.Title,
            cols));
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
        //
        // **同一道菜合并成一行**：单里同一道菜可能占好几行
        // （加过两次、或备注不同）。顾客拿到一张写着三行"拍黄瓜"的小票会以为算错了 ——
        // 而且 58mm 纸本来就窄，合并也让它短一截。
        // 合并键带上单价与单位：同名不同价的菜不能相加。
        lines.Add(TextLayout.FourCols("名称", "单价", "数量", "金额", cols));

        var totalCent = 0L;
        var merged = new List<(string Name, long PriceCent, string Unit, long Qty, long AmountCent)>();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var item in data.Items)
        {
            // 退光的菜不上小票：客人看到的就是实际要付的钱
            if (item.EffectiveQty <= 0)
            {
                continue;
            }

            var key = $"{item.DishName}\u0000{item.PriceCent}\u0000{item.Unit}";
            if (at.TryGetValue(key, out var index))
            {
                var row = merged[index];
                merged[index] = row with { Qty = row.Qty + item.EffectiveQty, AmountCent = row.AmountCent + item.EffectiveAmountCent };
            }
            else
            {
                at[key] = merged.Count;
                merged.Add((item.DishName, item.PriceCent, item.Unit, item.EffectiveQty, item.EffectiveAmountCent));
            }
        }

        foreach (var row in merged)
        {
            totalCent += row.AmountCent;

            // **小票不印单位**（店主 2026-11-21）：单位一挂上去名称列就更挤，
            // 58mm 纸上长菜名几乎必被截。数量列本身只有阿拉伯数字，已经够清楚。
            // 菜名放不下时折行（见 ItemRows），不再用省略号。
            foreach (var line in TextLayout.ItemRows(
                         row.Name,
                         Money.ToYuanText(row.PriceCent),
                         row.Qty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                         Money.ToYuanText(row.AmountCent),
                         cols))
            {
                lines.Add(line);
            }
        }

        lines.Add(TextLayout.Divider(cols));

        // ── 合计与实收 ──
        lines.Add(TextLayout.TwoCols("金额合计", Money.ToYuanWithSymbol(totalCent), cols));

        // 实收：正常等于应收；有优惠或部分收款时才是别的数，两者都印出来最清楚
        var paidCent = data.PaidCent > 0 ? data.PaidCent : totalCent;

        // **优惠多少用小字夹在两行之间**（用户 2026-11-01 要求）：
        // 顾客一眼看到"应收多少、实收多少、让了多少"，不用自己算减法。
        // 优先用落库的 discount_cent（收款时就定下来了），没写才退回相减 ——
        // 以后有别的减项时，这个数不会跟着含义漂移。
        var discount = data.Order.DiscountCent > 0
            ? data.Order.DiscountCent
            : Math.Max(0, totalCent - paidCent);

        if (discount > 0)
        {
            lines.Add(TextLayout.DiscountLine(discount, cols));
        }

        lines.Add(TextLayout.TwoCols("实收金额", Money.ToYuanWithSymbol(paidCent), cols));

        if (!string.IsNullOrWhiteSpace(data.Footer))
        {
            lines.Add(string.Empty);
            lines.Add(TextLayout.CenterLeft(data.Footer, cols));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// 构建 ESC/POS 字节流。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>全部用正常字号</b>（用户 2026-11-01："字体不用这么大，确保 58mm 足够用"）：
    /// 放大字号会把有效列数减半 —— 58mm 原本 32 列，店铺名放大后只放得下 16 列，
    /// 四列明细也会被挤到换行。正常字号下每一行都严格不超过 32 列，58mm 一定够用。
    /// 想突出重点靠<b>加粗</b>与居中，不靠放大。
    /// </para>
    /// <para>
    /// 切纸交给打印机自己：58mm 小票机一般也带切刀，
    /// 每完成一个打印任务切一刀（与厨房单一致，不额外发切纸指令）。
    /// </para>
    /// </remarks>
    public static byte[] BuildBuffer(ReceiptPrintData data)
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

            // 优惠那行印小字（字体 B）：它是解释性信息，不该和金额抢注意力
            if (line.TrimStart().StartsWith(TextLayout.DiscountPrefix, StringComparison.Ordinal))
            {
                builder.Small(line);
                continue;
            }

            // 只放大"店铺名称"一行会被 58mm 挤掉，所以整张小票统一正常字号：
            // 靠加粗 + 居中体现层级，不靠字号
            builder.Text(line, boldOn: i == 0);
        }

        builder.Blank(2);

        // 单号条码：便于事后扫码返查这一单
        if (!string.IsNullOrEmpty(data.Order.OrderNo))
        {
            builder.Barcode(data.Order.OrderNo, height: 50);
        }

        builder.Blank(2);
        return builder.Build();
    }
}

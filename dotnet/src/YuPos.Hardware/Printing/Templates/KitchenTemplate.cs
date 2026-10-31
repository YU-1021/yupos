using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>厨房单的一行菜品。</summary>
/// <param name="DishName">菜名</param>
/// <param name="Qty">数量（退菜行传正数，打印时自动加负号前缀）</param>
/// <param name="Remark">菜品备注，可空</param>
/// <param name="PriceCent">单价。**只用于内部传递，厨房单绝不打印价格**</param>
public sealed record KitchenLine(string DishName, long Qty, string? Remark, long PriceCent);

/// <summary>一张厨房单的内容（对应一类工单）。</summary>
/// <param name="Type">工单类型，见 <see cref="ItemChangeType"/></param>
/// <param name="Items">菜品</param>
public sealed record KitchenSection(string Type, IReadOnlyList<KitchenLine> Items);

/// <summary>厨房单的打印输入。</summary>
/// <param name="ShopName">店名</param>
/// <param name="Order">订单</param>
/// <param name="PrinterName">出品口（打印机名），可空</param>
/// <param name="Section">本张单的内容</param>
/// <param name="Cols">纸宽列数</param>
/// <param name="PrintTime">打印时间</param>
/// <param name="PrintRemark">菜品备注是否上厨房单</param>
public sealed record KitchenPrintData(
    string ShopName,
    Order Order,
    string? PrinterName,
    KitchenSection Section,
    int Cols,
    string PrintTime,
    bool PrintRemark);

/// <summary>
/// 厨房小票（分单）。
///
/// <para>
/// 三类工单，可单独出、也可按打印机分组出多张：
/// 首单（NORMAL，下单后送厨房）、加菜单（ADD，客人后加的菜必须单独通知）、
/// 退菜单（VOID，客人退的菜必须单独通知厨房停做）。
/// </para>
///
/// <para>
/// <b>硬性要求：厨房单不出现任何价格</b>，只有菜品、数量、桌号/单号、备注。
/// 这是行业惯例也是本项目的硬约定（厨房看价格没有意义，还会分散注意力）。
/// </para>
///
/// <para>
/// <b>菜品不做三列排版</b>：厨房单没有金额列，硬套列宽会把长菜名截断
/// （例如「蒜蓉小龙虾（大份）」会被切掉尾字）。菜名独占一行更适合厨房看。
/// </para>
/// </summary>
public static class KitchenTemplate
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        [ItemChangeType.Normal] = "厨 房 单",
        [ItemChangeType.Add] = "加 菜 单",
        [ItemChangeType.Void] = "退 菜 单"
    };

    private static readonly Dictionary<string, string> Tags = new(StringComparer.Ordinal)
    {
        [ItemChangeType.Normal] = "首单",
        [ItemChangeType.Add] = "加菜",
        [ItemChangeType.Void] = "退菜"
    };

    private static string TitleOf(string type) => Titles.GetValueOrDefault(type, "厨房单");

    private static string TagOf(string type) => Tags.GetValueOrDefault(type, string.Empty);

    /// <summary>数量文本：退菜带减号、加菜带加号，一眼能看出是取消还是新增</summary>
    private static string QtyText(string type, long qty) => type switch
    {
        ItemChangeType.Void => $"-{qty}",
        ItemChangeType.Add => $"+{qty}",
        _ => qty.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    /// <summary>渲染纯文本厨房单</summary>
    public static string RenderText(KitchenPrintData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.Cols > 0 ? data.Cols : 32;
        var type = data.Section.Type;
        var order = data.Order;
        var lines = new List<string>();

        lines.Add(TextLayout.CenterLeft(TitleOf(type), cols));
        lines.Add(TextLayout.CenterLeft($"—— {TagOf(type)} ——", cols));
        lines.Add(TextLayout.Divider(cols, '='));
        lines.Add(TextLayout.TwoCols("桌号", TableNumber.Display(order.TableNo), cols));
        lines.Add(TextLayout.TwoCols("单号", order.OrderNo, cols));
        lines.Add(TextLayout.TwoCols("下单", TimeText.Short(order.CreatedAt, data.PrintTime), cols));
        lines.Add(TextLayout.TwoCols("打印", TimeText.Short(data.PrintTime, data.PrintTime), cols));
        if (order.PeopleCount > 0)
        {
            lines.Add(TextLayout.TwoCols("人数", $"{order.PeopleCount} 人", cols));
        }

        if (!string.IsNullOrWhiteSpace(data.PrinterName))
        {
            lines.Add(TextLayout.TwoCols("出品口", data.PrinterName, cols));
        }

        lines.Add(TextLayout.Divider(cols, '='));

        foreach (var item in data.Section.Items)
        {
            if (item.Qty <= 0)
            {
                continue;
            }

            lines.Add($"{item.DishName}  ×{QtyText(type, item.Qty)}");

            // 菜品备注是否上厨房单由设置决定（有些店觉得备注会干扰厨师看数量）
            if (data.PrintRemark && !string.IsNullOrEmpty(item.Remark))
            {
                lines.Add($"  ▶ {item.Remark}");
            }
        }

        lines.Add(TextLayout.Divider(cols, '='));
        if (data.PrintRemark && !string.IsNullOrWhiteSpace(order.Remark))
        {
            lines.Add($"整单备注：{order.Remark}");
        }

        if (type == ItemChangeType.Void)
        {
            lines.Add(TextLayout.CenterLeft("※ 请厨房停做以上菜品 ※", cols));
        }

        if (type == ItemChangeType.Add)
        {
            lines.Add(TextLayout.CenterLeft("※ 客人加菜，请尽快出品 ※", cols));
        }

        lines.Add(string.Empty);
        lines.Add(TextLayout.CenterLeft("请核对桌号与数量", cols));
        lines.Add(string.Empty);

        return string.Join('\n', lines);
    }

    /// <summary>构建 ESC/POS 字节流（菜名放大、不含价格）</summary>
    public static byte[] BuildBuffer(KitchenPrintData data, int cutMode = 0)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.Cols > 0 ? data.Cols : 32;
        var type = data.Section.Type;
        var builder = new EscPosBuilder(cols);

        builder.Blank(1);
        builder.Title(TitleOf(type));
        builder.Center($"—— {TagOf(type)} ——");
        builder.Divider('=');

        builder.Kv("桌号", TableNumber.Display(data.Order.TableNo));
        builder.Kv("单号", data.Order.OrderNo);
        builder.Kv("下单", TimeText.Short(data.Order.CreatedAt, data.PrintTime));
        builder.Kv("打印", TimeText.Short(data.PrintTime, data.PrintTime));
        if (data.Order.PeopleCount > 0)
        {
            builder.Kv("人数", $"{data.Order.PeopleCount} 人");
        }

        if (!string.IsNullOrWhiteSpace(data.PrinterName))
        {
            builder.Kv("出品口", data.PrinterName);
        }

        builder.Divider('=');

        foreach (var item in data.Section.Items)
        {
            if (item.Qty <= 0)
            {
                continue;
            }

            // 菜名独占一行放大：厨房在嘈杂环境下也能看清，长菜名不会被列宽截断
            builder.Text(item.DishName, size: 0x01, boldOn: true);

            var remark = data.PrintRemark && !string.IsNullOrEmpty(item.Remark)
                ? $"   备注：{item.Remark}"
                : string.Empty;
            builder.Text($"  ×{QtyText(type, item.Qty)}{remark}");
            builder.Blank(1);
        }

        builder.Divider('=');

        if (data.PrintRemark && !string.IsNullOrWhiteSpace(data.Order.Remark))
        {
            builder.Text($"整单备注：{data.Order.Remark}");
        }

        if (type == ItemChangeType.Void)
        {
            builder.Text("※ 请厨房停做以上菜品 ※", TextAlign.Center, boldOn: true);
        }

        if (type == ItemChangeType.Add)
        {
            builder.Text("※ 客人加菜，请尽快出品 ※", TextAlign.Center, boldOn: true);
        }

        builder.Blank(1);
        builder.Center("请核对桌号与数量");
        builder.Blank(2);
        builder.Cut(cutMode);

        return builder.Build();
    }
}

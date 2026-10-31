using System.Globalization;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>出菜单 / 加菜单的单据类型。</summary>
public static class SlipType
{
    /// <summary>出菜单：当前整单的菜品清单</summary>
    public const string Order = "ORDER";

    /// <summary>加菜单：本次新增的菜</summary>
    public const string Add = "ADD";
}

/// <summary>出菜单/加菜单的一行菜品。</summary>
/// <param name="DishName">菜名</param>
/// <param name="Qty">份数</param>
/// <param name="Remark">菜品备注，可空</param>
/// <param name="CategoryName">分类名（用于分组，可空则归入「其他」）</param>
/// <param name="IsAddition">是否加菜行</param>
public sealed record OrderSlipLine(
    string DishName,
    long Qty,
    string? Remark,
    string? CategoryName,
    bool IsAddition);

/// <summary>出菜单/加菜单的打印输入。</summary>
public sealed record OrderSlipPrintData(
    string ShopName,
    Order Order,
    IReadOnlyList<OrderSlipLine> Items,
    string SlipType,
    IReadOnlyDictionary<string, int> CategoryOrder,
    int Cols,
    string PrintTime,
    bool PrintRemark);

/// <summary>
/// 出菜单 / 加菜单（前台给顾客与服务员核对用，**不含任何价格**）。
///
/// <para>与顾客小票的分工：</para>
/// <list type="bullet">
///   <item>出菜单：开单后就能打，只有菜名与份数，给服务员划菜核对；</item>
///   <item>加菜单：加菜后单独一张，只列本次新增；</item>
///   <item>顾客小票：<b>只有结算完成后</b>才打，带单价、合计与支付方式。</item>
/// </list>
///
/// <para>
/// <b>排版要点</b>（参考 example/xueyuan-web-h5 的 orderTicket.js 后定的）：
/// 桌号用最大字号放最上面；按分类分组并按分类 sort_no 排序（一趟按档口核对完）；
/// 多份按份拆行标「第1份」；备注为空时用「没有忌口」兜底（空行会让人以为漏打）。
/// </para>
///
/// <para>
/// <b>不看 print_kitchen</b>：那个开关只管送不送厨房。
/// 酒水、纸巾这些不送厨房的东西同样要上桌，所以必须列在出菜单上。
/// </para>
/// </summary>
public static class OrderSlipTemplate
{
    /// <summary>备注为空时的兜底文案</summary>
    public const string NoRemark = "没有忌口";

    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        [SlipType.Order] = "出 菜 单",
        [SlipType.Add] = "加 菜 单"
    };

    private static readonly Dictionary<string, string> Tags = new(StringComparer.Ordinal)
    {
        [SlipType.Order] = "请核对已点菜品",
        [SlipType.Add] = "本次新增"
    };

    private const int DefaultCategorySort = 999;

    private static string TitleOf(string slipType) => Titles.GetValueOrDefault(slipType, "出 菜 单");

    private static string TagOf(string slipType) => Tags.GetValueOrDefault(slipType, string.Empty);

    /// <summary>
    /// 按分类分组并按分类排序号排序（没有排序号的排最后）。
    /// </summary>
    public static IReadOnlyList<(string Category, IReadOnlyList<OrderSlipLine> Lines)> GroupByCategory(
        IEnumerable<OrderSlipLine> items,
        IReadOnlyDictionary<string, int> categoryOrder)
    {
        var groups = new Dictionary<string, List<OrderSlipLine>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var name = string.IsNullOrWhiteSpace(item.CategoryName) ? "其他" : item.CategoryName!;
            if (!groups.TryGetValue(name, out var list))
            {
                list = [];
                groups[name] = list;
            }

            list.Add(item);
        }

        return groups
            .OrderBy(g => categoryOrder.GetValueOrDefault(g.Key, DefaultCategorySort))
            .Select(g => (g.Key, (IReadOnlyList<OrderSlipLine>)g.Value))
            .ToArray();
    }

    /// <summary>
    /// 把一行菜展开成"每份一行"。
    /// </summary>
    /// <remarks>
    /// 这是给服务员划菜用的：哪一份没上，要能指着那一行说"这份还没来"。
    /// 数量为 1 时不标份号（一行一菜最干净）。
    /// </remarks>
    public static IReadOnlyList<(string Name, string Label, string? Remark)> ExpandPortions(OrderSlipLine item)
    {
        var qty = Math.Max(0, item.Qty);
        var rows = new List<(string, string, string?)>((int)Math.Min(qty, 64));

        for (var n = 1; n <= qty; n++)
        {
            rows.Add((
                item.DishName,
                qty > 1 ? $"第{n}份" : string.Empty,
                item.Remark));
        }

        return rows;
    }

    /// <summary>渲染纯文本出菜单/加菜单</summary>
    public static string RenderText(OrderSlipPrintData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.Cols > 0 ? data.Cols : 32;
        var slipType = data.SlipType == SlipType.Add ? SlipType.Add : SlipType.Order;
        var order = data.Order;
        var lines = new List<string>();

        // 桌号超大字：这是服务员第一眼要找的信息
        lines.Add(TextLayout.CenterLeft(TableNumber.Display(order.TableNo), cols));
        lines.Add(TextLayout.CenterLeft(TitleOf(slipType), cols));
        lines.Add(TextLayout.CenterLeft($"—— {TagOf(slipType)} ——", cols));
        lines.Add(TextLayout.Divider(cols, '='));

        if (!string.IsNullOrWhiteSpace(data.ShopName))
        {
            lines.Add(TextLayout.CenterLeft(data.ShopName, cols));
        }

        lines.Add(TextLayout.TwoCols("单号", order.OrderNo, cols));
        lines.Add(TextLayout.TwoCols("时间", TimeText.Short(data.PrintTime, data.PrintTime), cols));
        if (order.PeopleCount > 0)
        {
            lines.Add(TextLayout.TwoCols("人数", $"{order.PeopleCount} 人", cols));
        }

        if (data.PrintRemark)
        {
            lines.Add(TextLayout.TwoCols(
                "备注",
                string.IsNullOrWhiteSpace(order.Remark) ? NoRemark : order.Remark,
                cols));
        }

        lines.Add(TextLayout.Divider(cols, '='));

        var totalQty = 0;
        foreach (var (category, rows) in GroupByCategory(data.Items, data.CategoryOrder))
        {
            lines.Add($"【{category}】");

            foreach (var item in rows)
            {
                foreach (var (name, label, remark) in ExpandPortions(item))
                {
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    totalQty++;
                    lines.Add(TextLayout.TwoCols($" {name}", label, cols));
                    if (data.PrintRemark && !string.IsNullOrEmpty(remark))
                    {
                        lines.Add($"   ▶ {remark}");
                    }
                }
            }
        }

        lines.Add(TextLayout.Divider(cols, '='));
        lines.Add(TextLayout.TwoCols("共", $"{totalQty} 份", cols));

        return string.Join('\n', lines);
    }

    /// <summary>构建 ESC/POS 字节流（无价格、桌号超大字）</summary>
    public static byte[] BuildBuffer(OrderSlipPrintData data, int cutMode = 0)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.Cols > 0 ? data.Cols : 32;
        var slipType = data.SlipType == SlipType.Add ? SlipType.Add : SlipType.Order;
        var builder = new EscPosBuilder(cols);

        builder.Blank(1);

        // 桌号用最大字号居中：服务员远远就能对上桌
        builder.Text(TableNumber.Display(data.Order.TableNo), TextAlign.Center, size: 0x11, boldOn: true);
        builder.Text(TitleOf(slipType), TextAlign.Center, boldOn: true);
        builder.Center($"—— {TagOf(slipType)} ——");
        builder.Divider('=');

        if (!string.IsNullOrWhiteSpace(data.ShopName))
        {
            builder.Center(data.ShopName);
        }

        builder.Kv("单号", data.Order.OrderNo);
        builder.Kv("时间", TimeText.Short(data.PrintTime, data.PrintTime));
        if (data.Order.PeopleCount > 0)
        {
            builder.Kv("人数", $"{data.Order.PeopleCount} 人");
        }

        if (data.PrintRemark)
        {
            builder.Kv("备注", string.IsNullOrWhiteSpace(data.Order.Remark) ? NoRemark : data.Order.Remark);
        }

        builder.Divider('=');

        var totalQty = 0;
        foreach (var (category, rows) in GroupByCategory(data.Items, data.CategoryOrder))
        {
            builder.Text($"【{category}】", boldOn: true);

            foreach (var item in rows)
            {
                foreach (var (name, label, remark) in ExpandPortions(item))
                {
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    totalQty++;
                    // 菜名放大 + 份号右对齐：划菜时一眼一行
                    builder.Text(TextLayout.TwoCols(name, label, cols), size: 0x01, boldOn: true);
                    if (data.PrintRemark && !string.IsNullOrEmpty(remark))
                    {
                        builder.Text($"  ▶ {remark}");
                    }
                }
            }
        }

        builder.Divider('=');
        builder.Kv("共", $"{totalQty.ToString(CultureInfo.InvariantCulture)} 份");
        builder.Blank(2);
        builder.Cut(cutMode);

        return builder.Build();
    }
}

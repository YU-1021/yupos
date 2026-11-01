using YuPos.Domain.Entities;

namespace YuPos.Hardware.Printing.Templates;

/// <summary>
/// 厨房单的类型（就是纸上的大标题）。
/// </summary>
/// <remarks>
/// <b>一定要区分这三种</b>：厨师看到「加菜单」才知道要插单先做，
/// 看到「退菜单」才知道是<b>停做</b>而不是再做一份。
/// 只写一个笼统的"厨房单"会让厨房做错 —— 这是用户明确提过的问题。
/// </remarks>
public static class KitchenSlipKind
{
    /// <summary>首菜单：这一桌第一次送厨房的菜</summary>
    public const string First = "首菜单";

    /// <summary>加菜单：客人后来加的菜</summary>
    public const string Added = "加菜单";

    /// <summary>退菜单：客人退掉的菜，通知厨房停做</summary>
    public const string Voided = "退菜单";

    /// <summary>按变更类型取标题</summary>
    public static string Of(string? changeType) => changeType switch
    {
        ItemChangeType.Add => Added,
        ItemChangeType.Void => Voided,
        _ => First
    };
}

/// <summary>
/// 一张厨房单（= 一道菜，一张纸）。
/// </summary>
/// <param name="Kind">标题：首菜单 / 加菜单 / 退菜单</param>
/// <param name="TableText">桌台名（已格式化，如"6 号桌"）</param>
/// <param name="DishName">菜名</param>
/// <param name="Qty">份数</param>
/// <param name="Unit">单位（份 / 斤 / 瓶）</param>
public sealed record KitchenSlip(string Kind, string TableText, string DishName, long Qty, string Unit);

/// <summary>
/// 厨房单：**一道菜一张纸**，靠 80mm 机的刀片切开。
///
/// <para><b>格式（用户 2026-11-01 指定）</b>：</para>
/// <code>
///           首菜单
///          6 号桌
/// --------------------------------
/// 小炒肉  x2份
/// </code>
///
/// <para>
/// <b>为什么一道菜一张</b>：撕开之后每张纸对应一道菜，
/// 服务员按纸端菜、厨师按纸出菜，不会出现"一张纸列五道菜、
/// 端到一半不知道还差哪道"。多份也只印一行（<c>x3份</c>），
/// 不拆成三张 —— 一道菜做一次，拆开反而让厨房以为要做三次。
/// </para>
///
/// <para>
/// <b>一次投递、多次切纸</b>：整批菜合成一个打印任务，
/// 每张纸末尾发一条切纸指令，由打印机的刀片依次切开。
/// 比"每道菜起一个任务"快得多，也不会出现任务之间乱序。
/// </para>
/// </summary>
public static class KitchenSlipTemplate
{
    /// <summary>厨房单默认纸宽：80mm = 48 列（用户指定用 80mm 机）</summary>
    public const int DefaultCols = 48;

    /// <summary>渲染一张厨房单的文本</summary>
    public static string RenderText(KitchenSlip slip, int cols = DefaultCols)
    {
        ArgumentNullException.ThrowIfNull(slip);

        var width = cols > 0 ? cols : DefaultCols;

        return string.Join(
            '\n',
            TextLayout.CenterLeft(slip.Kind, width),
            TextLayout.CenterLeft(slip.TableText, width),
            TextLayout.Divider(width),
            QtyLine(slip));
    }

    /// <summary>
    /// 渲染一批厨房单（模拟打印写 .txt 时用）。
    /// </summary>
    /// <remarks>
    /// 每张之间插一行"✂"标记，让 txt 能看出打印机在哪儿切纸 ——
    /// 不然三张纸的文本会连成一片，看不出是一道菜一张。
    /// </remarks>
    public static string RenderBatchText(IReadOnlyList<KitchenSlip> slips, int cols = DefaultCols)
    {
        ArgumentNullException.ThrowIfNull(slips);

        var width = cols > 0 ? cols : DefaultCols;
        var blocks = slips.Select(s => RenderText(s, width));

        return string.Join($"\n{new string('=', width)} 切纸\n", blocks);
    }

    /// <summary>
    /// 构建整批厨房单的字节流：每张纸末尾带一条切纸指令。
    /// </summary>
    /// <param name="slips">要出的厨房单（一道菜一张）</param>
    /// <param name="cols">纸宽列数</param>
    /// <param name="cutMode">0 全切 / 1 半切；80mm 刀片机用全切</param>
    public static byte[] BuildBatchBuffer(IReadOnlyList<KitchenSlip> slips, int cols = DefaultCols, int cutMode = 0)
    {
        ArgumentNullException.ThrowIfNull(slips);

        var width = cols > 0 ? cols : DefaultCols;
        var builder = new EscPosBuilder(width);

        foreach (var slip in slips)
        {
            builder.Blank(1);

            // 标题（首菜单/加菜单/退菜单）双倍居中：厨师一眼看到是插单还是停做
            builder.Text(slip.Kind, TextAlign.Center, size: 0x11, boldOn: true);

            // 桌台名也双倍：服务员撕下纸就能对上桌
            builder.Text(slip.TableText, TextAlign.Center, size: 0x11, boldOn: true);

            builder.Divider('-');

            // 菜名正常字号：双倍会把长菜名截掉，而菜名恰恰是这张纸的内容
            builder.Text(QtyLine(slip), boldOn: true);

            builder.Blank(2);

            // 每张纸末尾切一刀 —— 这是"一道菜一张"能成立的关键
            builder.Cut(cutMode);
        }

        return builder.Build();
    }

    /// <summary>菜名与份数一行：<c>小炒肉  x2份</c></summary>
    private static string QtyLine(KitchenSlip slip) =>
        $"{slip.DishName}  x{slip.Qty}{slip.Unit}";
}

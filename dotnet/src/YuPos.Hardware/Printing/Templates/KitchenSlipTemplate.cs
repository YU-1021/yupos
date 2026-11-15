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
/// <param name="Kind">标题：首菜单 / 加菜单</param>
/// <param name="TableText">桌台名（已格式化，如"6 号桌"）</param>
/// <param name="DishName">菜名</param>
/// <param name="Qty">数量（同菜同备注的份数之和）</param>
/// <param name="Unit">单位（份 / 斤 / 瓶）</param>
/// <param name="Remark">备注（少辣 / 免葱），可空</param>
public sealed record KitchenSlip(
    string Kind,
    string TableText,
    string DishName,
    long Qty,
    string Unit,
    string? Remark = null);

/// <summary>
/// 厨房单：**一道菜一张纸**，靠 80mm 机的刀片切开。
///
/// <para><b>格式（用户 2026-11-01 定稿）</b>：</para>
/// <code>
///           首菜单
///          6 号桌
/// --------------------------------
/// 小炒肉  x2份
/// ※ 少辣
/// </code>
///
/// <para><b>一张纸 = 一道菜</b>：撕开之后每张对应一道菜，
/// 服务员按纸端菜、厨师按纸出菜，不会出现"一张纸列五道菜、端到一半不知道还差哪道"。
/// 同菜同备注的份数合成一行（<c>x2份</c>），不拆成两张 ——
/// 一道菜做一次，拆开反而让人以为要做两次。</para>
///
/// <para>
/// <b>但不同备注必须分成两张</b>：一份少辣、一份免葱合并成"x2份"，
/// 厨师就不知道该给哪一份少辣了 —— 所以分组键是（菜名 + 备注），不是只有菜名。
/// </para>
///
/// <para>
/// <b>备注打在菜名下方</b>（<c>※ 少辣</c>）：这是这张纸存在的另一半理由 ——
/// 备注不进小票（顾客不看）、不进菜单（每桌要求不同），
/// 唯一能把它传到厨房的路径就是这张纸。
/// </para>
///
/// <para>
/// <b>不写切纸指令</b>：80mm 机每完成一个打印任务自己切一刀，
/// 一次投递一张纸，刀片正好分开。
/// </para>
/// </summary>
public static class KitchenSlipTemplate
{
    /// <summary>厨房单默认纸宽：80mm = 48 列（用户指定用 80mm 机）</summary>
    public const int DefaultCols = 48;

    /// <summary>渲染一张厨房单的文本</summary>
    /// <param name="slip">要出的一张（一道菜）</param>
    /// <param name="cols">纸宽列数</param>
    /// <param name="printRemark">
    /// 是否把菜品备注打上去（对应设置里的「备注打到厨房单」）。
    /// 关掉时只省这一行，菜名与数量照打。
    /// </param>
    public static string RenderText(KitchenSlip slip, int cols = DefaultCols, bool printRemark = true)
    {
        ArgumentNullException.ThrowIfNull(slip);

        var width = cols > 0 ? cols : DefaultCols;
        var lines = new List<string>
        {
            TextLayout.CenterLeft(slip.Kind, width),
            TextLayout.CenterLeft(slip.TableText, width),
            TextLayout.Divider(width),
            QtyLine(slip)
        };

        // 备注打在菜名下方 —— 这是这张纸存在的另一半理由
        if (printRemark)
        {
            foreach (var line in RemarkLines(slip, width))
            {
                lines.Add(line);
            }
        }

        return string.Join('\n', lines);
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
    /// 构建**一张**厨房单的字节流。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>一张纸 = 一个打印任务</b>（用户 2026-11-01："把每一样菜分别放在不同的打印任务里"）。
    /// 所以这里只渲染一张，各张由调用方分别投递。
    /// </para>
    /// <para>
    /// <b>不写切纸指令</b>（用户明确："不需要你写切线"）：
    /// 80mm 机自带切纸，每完成一个打印任务就切一刀。
    /// 再发一条切纸指令只会多切一刀、白费一段纸。
    /// </para>
    /// </remarks>
    /// <param name="slip">要出的那一张（一道菜）</param>
    /// <param name="cols">纸宽列数</param>
    /// <param name="printRemark">是否把菜品备注打上去（设置里的「备注打到厨房单」）</param>
    public static byte[] BuildBuffer(KitchenSlip slip, int cols = DefaultCols, bool printRemark = true)
    {
        ArgumentNullException.ThrowIfNull(slip);

        var width = cols > 0 ? cols : DefaultCols;
        var builder = new EscPosBuilder(width);

        builder.Blank(1);

        // 标题（首菜单/加菜单）双倍居中：厨师一眼看到是新菜还是插单
        builder.Text(slip.Kind, TextAlign.Center, size: 0x11, boldOn: true);

        // 桌台名也双倍：服务员撕下纸就能对上桌
        builder.Text(slip.TableText, TextAlign.Center, size: 0x11, boldOn: true);

        builder.Divider('-');

        // 菜名正常字号：双倍会把长菜名截掉，而菜名恰恰是这张纸的内容。
        // 圈号（① ② …）跟着菜名一起打，与点菜页上那一份对得上
        builder.Text(QtyLine(slip), boldOn: true);

        // 备注加粗放大一档：厨师最容易漏的就是它（漏了就得回锅）
        if (printRemark)
        {
            foreach (var line in RemarkLines(slip, width))
            {
                builder.Text(line, size: 0x01, boldOn: true);
            }
        }

        return builder.Build();
    }

    /// <summary>菜名与数量一行：<c>小炒肉  x2份</c></summary>
    private static string QtyLine(KitchenSlip slip) =>
        $"{slip.DishName}  x{slip.Qty}{slip.Unit}";

    /// <summary>
    /// 备注行：<c>※ 少辣</c>，太长就折行（最多 3 行）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 前缀 <c>※</c> 是为了让它在纸上一眼与菜名区分开 ——
    /// 光秃秃一行"少辣"容易被当成又一道菜名。
    /// </para>
    /// <para>
    /// <b>为什么不再截成一行</b>：备注是唯一把"一份免葱"这类要求传到厨房的通道。
    /// 原来截断到 44 列，后半段直接被切掉，厨师照前半句做就错了。
    /// 折行只多占两行纸，比回锅一份菜便宜得多。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> RemarkLines(KitchenSlip slip, int width)
    {
        const string prefix = "※ ";

        if (string.IsNullOrWhiteSpace(slip.Remark))
        {
            return [];
        }

        var indent = new string(' ', TextLayout.Width(prefix));
        var budget = Math.Max(4, width - TextLayout.Width(prefix));

        var wrapped = TextLayout.Wrap(slip.Remark, budget, maxLines: 3);

        var lines = new List<string>(wrapped.Count);

        for (var i = 0; i < wrapped.Count; i++)
        {
            lines.Add(i == 0 ? prefix + wrapped[i] : indent + wrapped[i]);
        }

        return lines;
    }
}

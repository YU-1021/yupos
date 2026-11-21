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

    /// <summary>
    /// 切纸方式（写在打印机配置里的字符串）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要做成可配</b>：80mm 的佳博机支持全切（<c>GS V A 00</c>）与半切（<c>GS V B 00</c>）
    /// （厂商 <c>POSDLL</c> 里 <c>POS_CUT_MODE_FULL/PARTIAL</c> 就是这两个值），
    /// 但**不同机型对"是否每个打印任务自动切"的默认设置不一样** ——
    /// 现场这台就没切，纸连成一条。写死全切对绝大多数机器是对的，
    /// 可一旦某台只认半切（纸太厚时全切会卡刀），就得能改，而不是重新编译。
    /// </remarks>
    public static class CutMode
    {
        public const string Full = "full";
        public const string Partial = "partial";
        public const string None = "none";

        /// <summary>默认：全切</summary>
        public const string Default = Full;

        /// <summary>把配置里的值收敛成三个之一（兼容旧的数字 0/1）</summary>
        public static string Normalize(string? mode) => mode?.Trim().ToLowerInvariant() switch
        {
            None => None,
            Partial => Partial,
            "1" => Partial,       // 旧配置里 cutMode 是数字：1 = 半切
            "0" or "" or null => Full,
            _ => Default
        };
    }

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
            // 标题缩一档（双高、正常宽）：店主 2026-11-21 "「菜单」两个字可以调小"。
            // 菜名才是厨师真正要看的，标题不需要和它抢纸面
            TextLayout.CenterLeft(slip.Kind, width),
            TextLayout.CenterLeft(slip.TableText, width),
            TextLayout.Divider(width)
        };

        // 菜名在纸上是双倍字且居中（见 BuildBuffer），文本预览照同样规则折行、居中
        foreach (var line in DishLines(slip, width / 2))
        {
            lines.Add(TextLayout.CenterLeft(line, width));
        }

        // 备注打在菜名下方 —— 这是这张纸存在的另一半理由
        if (printRemark)
        {
            foreach (var line in RemarkLines(slip, width))
            {
                lines.Add(line);
            }
        }

        // 切纸标记：txt 里看不出实机有没有切，至少标出"这里应该断"。
        // 用短横填满剩余宽度，保证整行不超过纸宽（超了会被打印机折在随机位置）
        var marker = " 切纸";
        lines.Add(new string('-', Math.Max(0, width - TextLayout.Width(marker))) + marker);

        return string.Join('\n', lines);
    }

    /// <summary>
    /// 渲染一批厨房单（模拟打印写 .txt 时用）。
    /// </summary>
    /// <remarks>
    /// 每张自己的文本末尾已经带了"切纸"标记（实机也会切），
    /// 所以这里只是首尾相接，不再额外插分隔行 —— 否则会出现两条切纸标记。
    /// </remarks>
    public static string RenderBatchText(IReadOnlyList<KitchenSlip> slips, int cols = DefaultCols)
    {
        ArgumentNullException.ThrowIfNull(slips);

        var width = cols > 0 ? cols : DefaultCols;
        var blocks = slips.Select(s => RenderText(s, width));

        return string.Join('\n', blocks);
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
    /// <param name="cutMode">切纸方式，见 <see cref="CutMode"/>；默认全切</param>
    public static byte[] BuildBuffer(
        KitchenSlip slip,
        int cols = DefaultCols,
        bool printRemark = true,
        string? cutMode = null)
    {
        ArgumentNullException.ThrowIfNull(slip);

        var width = cols > 0 ? cols : DefaultCols;
        var builder = new EscPosBuilder(width);

        builder.Blank(1);

        // 标题（首菜单/加菜单/退菜单）**双高不双宽**：店主 2026-11-21 让标题小一点。
        // 双倍宽会把"首菜单"撑满半张纸，而厨师真正要认的是下面的菜名
        builder.Text(slip.Kind, TextAlign.Center, size: 0x01, boldOn: true);

        // 桌台名仍双倍：服务员撕下纸就能对上桌
        builder.Text(slip.TableText, TextAlign.Center, size: 0x11, boldOn: true);

        builder.Divider('-');

        // **菜名双倍字且居中**：这张纸存在的理由就是让厨师看清"要做什么菜"，
        // 正常字号在 80mm 纸上离一米远就看不清（店主的原话：菜名太小）。
        // 双倍之后可用宽度只有一半，所以按 width/2 折行 ——
        // 直接丢一整行给打印机会在纸边被硬切掉，反而更难认。
        foreach (var line in DishLines(slip, width / 2))
        {
            builder.Text(line, TextAlign.Center, size: 0x11, boldOn: true);
        }

        // 备注加粗放大一档：厨师最容易漏的就是它（漏了就得回锅）
        if (printRemark)
        {
            foreach (var line in RemarkLines(slip, width))
            {
                builder.Text(line, size: 0x01, boldOn: true);
            }
        }

        // **必须显式切纸**：原来注释写"80mm 机每完成一个任务自己切一刀"，
        // 现场这台佳博并没有切 —— 一晚上的单连成一条纸带，撕都撕不开。
        // 先走 3 行让最后一行离开打印头（切刀在打印头前面一点），再发切纸指令。
        builder.Blank(3);

        var mode = CutMode.Normalize(cutMode);
        if (mode == CutMode.Full)
        {
            builder.Cut(0);
        }
        else if (mode == CutMode.Partial)
        {
            builder.Cut(1);
        }

        return builder.Build();
    }

    /// <summary>
    /// 菜名（含数量）按"双倍字可用宽度"折行，最多 2 行。
    /// </summary>
    /// <remarks>
    /// 双倍字一行只能放 <c>width/2</c> 个汉字宽。长菜名（"招牌蒜蓉小龙虾"）
    /// 不折行就会被打印机在纸边硬切；折成两行，厨师至少能读全。
    /// 超过两行时用省略号收口，并在备注里能看到完整要求。
    /// </remarks>
    private static IReadOnlyList<string> DishLines(KitchenSlip slip, int doubleWidth) =>
        TextLayout.Wrap(QtyLine(slip), Math.Max(4, doubleWidth), maxLines: 2);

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

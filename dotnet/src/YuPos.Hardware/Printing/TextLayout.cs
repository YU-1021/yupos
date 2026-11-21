using System.Text;
using YuPos.Domain;

namespace YuPos.Hardware.Printing;

/// <summary>
/// 小票排版工具：按**显示宽度**对齐，而不是按字符个数。
///
/// <para>
/// <b>为什么必须按显示宽度</b>：热敏打印机上汉字占 2 个字符位、ASCII 占 1 个。
/// 用 <c>string.Length</c> 对齐的话，"小炒肉"（3 字符）和 "abc"（3 字符）会被当成一样宽，
/// 打出来菜名与金额就错位 —— 58mm 小票整不整齐全看这里。
/// </para>
///
/// <para>判断规则与旧版一致：CJK、全角标点算 2 列，其余算 1 列。</para>
/// </summary>
public static class TextLayout
{
    /// <summary>字符的显示宽度：CJK / 全角 = 2，其余 = 1</summary>
    public static int Width(char ch) => IsWide(ch) ? 2 : 1;

    /// <summary>字符串的显示宽度</summary>
    public static int Width(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            total += RuneWidth(rune);
        }

        return total;
    }

    /// <summary>
    /// 一个 rune 的显示宽度。
    /// </summary>
    /// <remarks>
    /// <b>代理对按 2 列算</b>（emoji、部分生僻字）：它们在实际纸面上占两个汉字宽。
    /// 原来逐 <c>char</c> 累加会把一个 emoji 算成 2 个 1 列 = 2 列 ——
    /// 数值上碰巧也是 2，但截断/折行时会把它从中间切开，打出来是半个字符。
    /// </remarks>
    private static int RuneWidth(Rune rune) =>
        rune.IsBmp ? Width((char)rune.Value) : 2;

    /// <summary>
    /// 该字符是否占两列。
    /// </summary>
    /// <remarks>
    /// 区间与旧版逐个对应，不要"顺手"改成 <c>char.IsLetter</c> 之类 ——
    /// 那会把日文假名、韩文、全角符号的宽度算错，而这些在实际菜名里会出现
    /// （例如全角括号「（大份）」、全角逗号）。
    /// </remarks>
    private static bool IsWide(char ch) =>
        ch is >= '\u1100' and <= '\u115f' ||   // 韩文字母
        ch is >= '\u2e80' and <= '\ua4cf' ||   // CJK 部首、假名、注音、汉字
        ch is >= '\uac00' and <= '\ud7a3' ||   // 韩文音节
        ch is >= '\uf900' and <= '\ufaff' ||   // CJK 兼容汉字
        ch is >= '\ufe30' and <= '\ufe4f' ||   // CJK 兼容形式（含全角括号）
        ch is >= '\uff00' and <= '\uff60' ||   // 全角 ASCII
        ch is >= '\uffe0' and <= '\uffe6';     // 全角货币符号

    /// <summary>按显示宽度截断（不会把汉字截成半个）</summary>
    public static string Truncate(string? text, int maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0)
        {
            return string.Empty;
        }

        var used = 0;
        var builder = new System.Text.StringBuilder(text.Length);

        // **按 rune 走而不是按 char**：emoji 这类代理对占两个 char，
        // 逐 char 处理会把它们拆成两半（打出来是"烫烫烫"或者半个方块）
        foreach (var rune in text.EnumerateRunes())
        {
            var w = RuneWidth(rune);
            if (used + w > maxWidth)
            {
                break;
            }

            used += w;
            builder.Append(rune.ToString());
        }

        var result = builder.ToString();
        return result.Length >= text.Length ? text : result;
    }

    /// <summary>左对齐并用空格补到指定宽度</summary>
    public static string PadRight(string? text, int width)
    {
        var truncated = Truncate(text, width);
        return truncated + new string(' ', Math.Max(0, width - Width(truncated)));
    }

    /// <summary>右对齐并用空格补到指定宽度</summary>
    /// <remarks>
    /// 超宽时**从左边截断**（保留右端）：这一列装的是金额与数量，
    /// 小数部分比高位更重要 —— "12800.00" 截成 "12800.0" 顾客会以为少收了一毛，
    /// 而截成 "2800.00" 至少还能看出个位数被吃掉。
    /// </remarks>
    public static string PadLeft(string? text, int width)
    {
        var value = text ?? string.Empty;
        var truncated = TruncateLeft(value, width);
        return new string(' ', Math.Max(0, width - Width(truncated))) + truncated;
    }

    /// <summary>从左侧截断，保留右端（用于金额、数量这类右对齐数字列）</summary>
    public static string TruncateLeft(string? text, int width)
    {
        var value = text ?? string.Empty;

        if (width <= 0)
        {
            return string.Empty;
        }

        if (Width(value) <= width)
        {
            return value;
        }

        // 从右往左累加，直到放不下（保证不会切半个汉字，也不会切半个 emoji）
        var taken = new List<Rune>();
        var used = 0;

        foreach (var rune in value.EnumerateRunes().Reverse())
        {
            var chWidth = RuneWidth(rune);

            if (used + chWidth > width)
            {
                break;
            }

            taken.Add(rune);
            used += chWidth;
        }

        taken.Reverse();

        return string.Concat(taken.Select(r => r.ToString()));
    }

    /// <summary>居中并用空格补齐（左侧少一个空格时靠左，与旧版一致）</summary>
    public static string PadCenter(string? text, int width)
    {
        var truncated = Truncate(text, width);
        var space = Math.Max(0, width - Width(truncated));
        var left = space / 2;
        return new string(' ', left) + truncated + new string(' ', space - left);
    }

    /// <summary>
    /// 两列排版：左侧说明靠左，右侧数值靠右。
    /// </summary>
    public static string TwoCols(string? left, string? right, int width)
    {
        var r = right ?? string.Empty;
        var rightWidth = Width(r);
        var leftWidth = Math.Max(0, width - rightWidth);
        return PadRight(left, leftWidth) + r;
    }

    /// <summary>三列排版：名称 / 数量 / 金额（数量 5 列、金额按内容取宽，下限 10）</summary>
    public static string ThreeCols(string? name, string? qty, string? amount, int width)
    {
        const int qtyWidth = 5;

        // 与 FourCols 同理：金额列跟着内容长，绝不让 PadLeft 从左边吃掉数字
        var amountWidth = Math.Max(10, Width(amount ?? string.Empty));
        var nameWidth = Math.Max(4, width - qtyWidth - amountWidth);

        return PadRight(name, nameWidth) + PadLeft(qty, qtyWidth) + PadLeft(amount, amountWidth);
    }

    /// <summary>
    /// 居中（左侧补空格，不补齐右侧）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="PadCenter"/> 的区别：这个方法用于文本版小票 ——
    /// 文本版不该在行尾留一堆空格，否则逐行比对与人工查看都很吵。
    /// </remarks>
    public static string CenterLeft(string? text, int width)
    {
        var value = text ?? string.Empty;
        var pad = Math.Max(0, (width - Width(value)) / 2);
        return new string(' ', pad) + value;
    }

    /// <summary>
    /// 四列排版：名称 / 单价 / 数量 / 金额（消费小票用）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 列宽固定为 数量 5 / 单价 7 / 金额 7，剩下的都给名称（58mm 下是 13 列）。
    /// </para>
    /// <para>
    /// <b>数量给 5 列而不是 4</b>：数据只有一两位数字，但表头"数量"要 4 列 ——
    /// 给 4 列时表头会与"单价"挤成"单价数量"，看不出是两列。
    /// 这一列是从金额列挪过来的：金额 7 列放得下 9999.99，够用。
    /// </para>
    /// <para>
    /// 长菜名在 58mm 上会被截断（带省略号），这是"四列 + 窄纸"的必然；
    /// 想让菜名完整就登记一台 80mm 的小票机。
    /// </para>
    /// <para>
    /// <b>数字列按内容取宽，绝不截断金额</b>：`Money.ToYuanText` 不带千分位，
    /// 所以 10000 元以上就是 8 个字符，超过原来固定的 7 列 —— 那时
    /// `PadLeft` 会把 `12800.00` 截成 `12800.0`，顾客看到的钱和实收不一样。
    /// 宁可挤窄菜名列，也不能让金额少一位。
    /// </para>
    /// </remarks>
    public static string FourCols(string? name, string? price, string? qty, string? amount, int width)
    {
        const int qtyWidth = 5;

        // 金额与单价按实际内容取宽（下限仍是 7，保证表头能对齐）
        var priceWidth = Math.Max(7, Width(price ?? string.Empty));
        var amountWidth = Math.Max(7, Width(amount ?? string.Empty));

        // 名称列吃掉剩下的；实在挤不下就压到 4 列（宁可菜名带省略号，也不能糊掉金额）
        var nameWidth = Math.Max(4, width - qtyWidth - priceWidth - amountWidth);

        return PadRight(TruncateEllipsis(name, nameWidth), nameWidth)
            + PadLeft(price, priceWidth)
            + PadLeft(qty, qtyWidth)
            + PadLeft(amount, amountWidth);
    }
    /// <summary>
    /// 小票明细行：菜名放得下就一行；**放不下就折行，绝不省略**。
    /// </summary>
    /// <param name="name">菜名（不再带单位，见 <see cref="FourCols"/> 的说明）</param>
    /// <param name="price">单价文本</param>
    /// <param name="qty">数量文本</param>
    /// <param name="amount">金额文本</param>
    /// <param name="width">纸宽列数</param>
    /// <remarks>
    /// <para>
    /// <b>为什么要折行而不是截断</b>（店主 2026-11-21）：58mm 纸的名称列只有十几列，
    /// 菜名一被省略号截掉，顾客与小票对不上账："蒜蓉小龙…"到底是哪道菜？
    /// 金额挤一行也放不下，所以折行时把数字三列留在**最后一行**，前面几行只印菜名，
    /// 顾客仍然能一眼把菜和钱对上。
    /// </para>
    /// <para>
    /// 数字列宽度仍按内容取（<see cref="FourCols"/> 的规矩）：宁可挤窄菜名列，
    /// 也不能让金额少一位。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ItemRows(
        string? name,
        string? price,
        string? qty,
        string? amount,
        int width)
    {
        const int qtyWidth = 5;

        var priceWidth = Math.Max(7, Width(price ?? string.Empty));
        var amountWidth = Math.Max(7, Width(amount ?? string.Empty));
        var nameWidth = Math.Max(4, width - qtyWidth - priceWidth - amountWidth);

        // 不设 maxLines：菜名宁可多占一行，也要完整印出来
        var parts = Wrap(name, nameWidth);

        if (parts.Count <= 1)
        {
            return [FourCols(name, price, qty, amount, width)];
        }


        var rows = new List<string>(parts.Count);
        var trailing = new string(' ', priceWidth + qtyWidth + amountWidth);

        for (var i = 0; i < parts.Count - 1; i++)
        {
            rows.Add(PadRight(parts[i], nameWidth) + trailing);
        }

        rows.Add(FourCols(parts[^1], price, qty, amount, width));

        return rows;
    }

    /// <summary>
    /// 优惠标注的固定前缀。
    /// </summary>
    /// <remarks>
    /// 单独抽成常量是因为小票的<b>文本渲染</b>与<b>字节流转小字</b>要靠它对齐：
    /// 字节流那边逐行判断"这行是不是优惠标注"，靠前缀比靠位置可靠。
    /// </remarks>
    public const string DiscountPrefix = "（优惠";

    /// <summary>
    /// 优惠标注一行：<c>（优惠 -￥13.00）</c>，右对齐贴在两行金额之间。
    /// </summary>
    /// <remarks>
    /// 顾客一眼看到"应收多少、实收多少、让了多少"，不用自己算减法。
    /// </remarks>
    public static string DiscountLine(long discountCent, int width) =>
        PadLeft($"{DiscountPrefix} -{Money.ToYuanWithSymbol(discountCent)}）", width);

    /// <summary>重复字符成一行分隔线</summary>
    /// <summary>
    /// 截断并加省略号（列宽不足时用）。
    /// </summary>
    /// <remarks>
    /// 直接硬截会留下"蒜蓉小龙虾（"这种断在半个括号上的残句，
    /// 看的人以为菜名就长这样。加个省略号至少说明"这里被截了"。
    /// </remarks>
    public static string TruncateEllipsis(string? text, int maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0)
        {
            return string.Empty;
        }

        if (Width(text) <= maxWidth)
        {
            return text;
        }

        // 留一个省略号的宽度（'…' 是宽字符，占 2 列）
        var budget = maxWidth - 2;
        var builder = new System.Text.StringBuilder();
        var used = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var w = RuneWidth(rune);
            if (used + w > budget)
            {
                break;
            }

            builder.Append(rune.ToString());
            used += w;
        }

        return builder.Append('…').ToString();
    }

    public static string Divider(int cols, char ch = '-') => new(ch, Math.Max(0, cols));

    /// <summary>
    /// 按显示宽度折行（宽字符算 2 列）。
    /// </summary>
    /// <param name="text">原文；内部的换行也照样断行</param>
    /// <param name="width">每行最多几列</param>
    /// <param name="maxLines">最多几行；超出时最后一行加 <c>…</c> 表示后文被略</param>
    /// <remarks>
    /// <b>为什么需要折行</b>：备注是<b>唯一</b>把"少辣/免葱"传到厨房的通道，
    /// 而它原来被截到一行 —— 备注写长一点，后半段（往往是"一份免葱"这种关键差别）
    /// 直接被切掉，厨师照前半句做，菜就错了。宁可多占两行纸。
    /// </remarks>
    public static IReadOnlyList<string> Wrap(string? text, int width, int maxLines = 0)
    {
        if (string.IsNullOrWhiteSpace(text) || width <= 0)
        {
            return [];
        }

        var limit = width;
        var lines = new List<string>();
        var current = new System.Text.StringBuilder();
        var used = 0;

        foreach (var rune in text.Trim().EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                lines.Add(current.ToString().TrimEnd());
                current.Clear();
                used = 0;
                continue;
            }

            if (rune.Value == '\r')
            {
                continue;
            }

            var w = RuneWidth(rune);

            // 一行满了就断（半角字符放不进剩余列时也断，不允许溢出纸宽）
            if (used > 0 && used + w > limit)
            {
                lines.Add(current.ToString().TrimEnd());
                current.Clear();
                used = 0;
            }

            current.Append(rune.ToString());
            used += w;
        }

        if (current.Length > 0)
        {
            lines.Add(current.ToString().TrimEnd());
        }

        if (maxLines > 0 && lines.Count > maxLines)
        {
            var kept = lines.Take(maxLines).ToList();
            kept[^1] = Truncate(kept[^1], Math.Max(1, limit - 2)) + "…";

            return kept;
        }

        return lines;
    }

    /// <summary>把多行文本按换行拆开（兼容 CRLF）</summary>
    public static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
}

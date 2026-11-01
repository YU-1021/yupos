namespace YuPos.Hardware.Printing.Templates;

/// <summary>
/// 测试打印页。
///
/// <para>
/// <b>为什么值得单独做一张纸</b>：装机时最常出三种问题，
/// 而且都是"纸出来了才知道"：
/// </para>
/// <list type="number">
///   <item><b>纸宽填错了</b> —— 58mm 按 80mm 打，右边会被切掉；</item>
///   <item><b>中文乱码</b> —— 打印机编码没设对（本系统按 GB18030 发送）；</item>
///   <item><b>选错机器</b> —— 打到别的打印机上了（比如把厨房单打到小票机）。</item>
/// </list>
/// <para>
/// 这张纸把三件事都印出来：<b>打印机名与用途</b>（确认没打错机器）、
/// <b>纸宽</b>（确认列数）、以及<b>一行正好占满纸宽的数字尺</b>
/// （换行位置不对或右边被切，一眼就看得出来）。
/// </para>
/// </summary>
public static class TestPageTemplate
{
    /// <summary>测试页输入</summary>
    /// <param name="PrinterName">打印机名（Windows 里的名字）</param>
    /// <param name="UsageText">用途的中文说明（小票机 / 厨房机）</param>
    /// <param name="PaperCols">纸宽列数：32=58mm / 48=80mm</param>
    /// <param name="PrintedAt">打印时间文本</param>
    public sealed record TestPageData(
        string PrinterName,
        string UsageText,
        int PaperCols,
        string PrintedAt);

    /// <summary>渲染测试页文本</summary>
    public static string RenderText(TestPageData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var mm = cols >= 48 ? "80mm" : "58mm";

        // 前缀占的是**列数**不是字符数：中文一个字占 2 列，
        // 按字符数减会把"打印机："当成 4 列，名字长一点就折行（踩过一次）。
        const string namePrefix = "打印机：";
        var nameBudget = Math.Max(4, cols - TextLayout.Width(namePrefix));

        var lines = new List<string>
        {
            TextLayout.CenterLeft("测试打印", cols),
            TextLayout.Divider(cols),
            $"{namePrefix}{TextLayout.TruncateEllipsis(data.PrinterName, nameBudget)}",
            $"用途：{data.UsageText}",
            $"纸宽：{cols} 列（{mm}）",
            $"时间：{data.PrintedAt}",
            TextLayout.Divider(cols),
            "宽度校验（下面一行应正好占满）：",
            Ruler(cols),
            TextLayout.Divider(cols),
            "中文宽度校验：",
            "大排档收银系统",
            TextLayout.Divider(cols),
            TextLayout.CenterLeft("上面数字尺若换行或右边被切，", cols),
            TextLayout.CenterLeft("说明纸条宽度填错了。", cols)
        };

        return string.Join('\n', lines);
    }

    /// <summary>构建 ESC/POS 字节流</summary>
    public static byte[] BuildBuffer(TestPageData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var cols = data.PaperCols > 0 ? data.PaperCols : 32;
        var builder = new EscPosBuilder(cols);

        builder.Blank(1);

        var lines = TextLayout.SplitLines(RenderText(data));
        for (var i = 0; i < lines.Length; i++)
        {
            builder.Text(lines[i].TrimEnd(), boldOn: i == 0);
        }

        builder.Blank(2);
        return builder.Build();
    }

    /// <summary>
    /// 生成一行正好 <paramref name="cols"/> 列的数字尺。
    /// </summary>
    /// <remarks>
    /// 用 0-9 循环，超过 10 列时再接 "0123…"：
    /// 这样一眼能看出"第几个字符开始换行"，比一排 9 好数。
    /// </remarks>
    private static string Ruler(int cols)
    {
        var chars = new char[cols];

        for (var i = 0; i < cols; i++)
        {
            chars[i] = (char)('0' + (i % 10));
        }

        return new string(chars);
    }
}

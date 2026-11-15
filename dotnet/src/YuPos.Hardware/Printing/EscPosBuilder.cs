namespace YuPos.Hardware.Printing;

/// <summary>
/// ESC/POS 文档构建器。
///
/// <para>
/// 把"排版"与"投递"分开：本类只负责拼字节，投递（RAW / 模拟）由别的类做。
/// 这样换打印机（串口、网口、厂商 SDK）时只需替换投递层。
/// </para>
///
/// <para>
/// 构造时会自动写入初始化与汉字模式两条指令 —— 旧版也这么做。
/// 少了汉字模式，中文会按单字节解析成乱码；少了初始化，上一张单的字号与对齐会残留。
/// </para>
/// </summary>
public sealed class EscPosBuilder
{
    private readonly List<byte[]> _nodes = [];

    public EscPosBuilder(int paperCols = 32)
    {
        Cols = paperCols > 0 ? paperCols : 32;
        _nodes.Add(EscPosCommands.Init);
        _nodes.Add(EscPosCommands.ChineseModeOn);
    }

    /// <summary>纸宽列数（58mm=32 / 80mm=48）</summary>
    public int Cols { get; }

    /// <summary>追加原始字节</summary>
    public EscPosBuilder Raw(byte[]? buffer)
    {
        if (buffer is { Length: > 0 })
        {
            _nodes.Add(buffer);
        }

        return this;
    }

    /// <summary>
    /// 追加一行文本。
    /// </summary>
    /// <remarks>
    /// 指令顺序必须与旧版一致：对齐 → 放大 → 加粗 → 正文 → 关加粗 → 复位字号。
    /// 顺序换了（例如先加粗后对齐）字节流就不同，逐字节比对会失败，
    /// 而且某些老打印机会把"加粗"一直保留到复位为止，导致后面整张单都是粗体。
    /// </remarks>
    public EscPosBuilder Text(string? text, TextAlign align = TextAlign.Left, byte size = 0, bool boldOn = false)
    {
        _nodes.Add(EscPosCommands.Align(align));
        if (size != 0)
        {
            _nodes.Add(EscPosCommands.TextSize(size));
        }

        if (boldOn)
        {
            _nodes.Add(EscPosCommands.Bold(true));
        }

        _nodes.Add(Gb18030.Instance.GetBytes(Sanitize(text) + "\n"));

        if (boldOn)
        {
            _nodes.Add(EscPosCommands.Bold(false));
        }

        if (size != 0)
        {
            _nodes.Add(EscPosCommands.TextSize(0));
        }

        return this;
    }

    /// <summary>居中大字标题（常用于「厨房单」「消费小票」）</summary>
    public EscPosBuilder Title(string? text, byte size = 0x11) =>
        Text(text, TextAlign.Center, size, boldOn: true);

    public EscPosBuilder Center(string? text) => Text(text, TextAlign.Center);

    public EscPosBuilder Right(string? text) => Text(text, TextAlign.Right);

    /// <summary>两列行（左说明 + 右数值）</summary>
    public EscPosBuilder Kv(string? left, string? right, byte size = 0, bool boldOn = false) =>
        Text(TextLayout.TwoCols(left, right, Cols), TextAlign.Left, size, boldOn);

    /// <summary>分隔线</summary>
    public EscPosBuilder Divider(char ch = '-') => Text(TextLayout.Divider(Cols, ch));

    /// <summary>
    /// 小字一行（字体 B）。
    /// </summary>
    /// <remarks>
    /// <c>GS !</c> 只能放大不能缩小，所以"小字"只能切到字体 B
    /// （多数热敏机上它更窄更小）。打完立刻切回字体 A ——
    /// 忘了切回去的话，后面所有行都会变成小字，而那种错在纸上很难一眼看出。
    /// </remarks>
    public EscPosBuilder Small(string? text, TextAlign align = TextAlign.Left)
    {
        if (string.IsNullOrEmpty(text))
        {
            return this;
        }

        _nodes.Add(EscPosCommands.FontB(true));
        _nodes.Add(EscPosCommands.Align(align));
        _nodes.Add(Gb18030.Instance.GetBytes(Sanitize(text) + "\n"));
        _nodes.Add(EscPosCommands.FontB(false));

        return this;
    }

    /// <summary>
    /// 净化文本：**不允许把控制字符送进打印机**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// ESC/POS 的指令就是 <c>0x1B</c>、<c>0x1C</c>、<c>0x1D</c> 开头的单字节序列，
    /// 而 GB18030 会把 <c>U+001B</c> 原样编成 <c>0x1B</c>。于是只要有人把
    /// 一个 ESC 字符粘进菜名或备注（从富文本/别的程序复制时会带出来），
    /// 后面跟的字符就变成了**打印机指令**：
    /// <c>"\x1B@"</c> 复位打印机（字号对齐全丢）、<c>"\x1DVA"</c> 直接切纸、
    /// <c>"\x1Bp\x00\x19\xfa"</c> 弹钱箱。
    /// </para>
    /// <para>
    /// 处理办法：除换行外的所有控制字符（以及 <c>0x7F</c>）替换成空格，
    /// <c>\r</c> 直接丢弃（否则 Windows 的 <c>\r\n</c> 会多出一行空白）。
    /// 换行只保留在 <see cref="Text"/> 之外显式使用的地方（<c>Small</c> 多行）。
    /// </para>
    /// </remarks>
    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(text.Length);

        foreach (var ch in text)
        {
            if (ch == '\r')
            {
                continue;
            }

            // 换行保留（多行内容靠它分行），其余控制字符一律变空格
            if (ch != '\n' && (char.IsControl(ch) || ch == '\u007f'))
            {
                builder.Append(' ');
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    /// <summary>走纸</summary>
    public EscPosBuilder Blank(int lines = 1)
    {
        _nodes.Add(EscPosCommands.Feed(lines));
        return this;
    }

    /// <summary>条码</summary>
    public EscPosBuilder Barcode(string? content, byte height = 60, byte width = 2, byte hri = 2)
    {
        var bytes = EscPosCommands.Barcode128(content, height, width, hri);
        if (bytes.Length > 0)
        {
            _nodes.Add(bytes);
        }

        return this;
    }

    /// <summary>切纸：0 全切 / 1 半切</summary>
    public EscPosBuilder Cut(int mode = 0)
    {
        _nodes.Add((mode == 1 ? EscPosCommands.CutHalf : EscPosCommands.CutFull).ToArray());
        return this;
    }    /// <summary>弹钱箱：0 二号脚 / 1 五号脚</summary>
    public EscPosBuilder OpenDrawer(int pin = 0)
    {
        _nodes.Add((pin == 1 ? EscPosCommands.CashDrawerPin5 : EscPosCommands.CashDrawerPin2).ToArray());
        return this;
    }

    /// <summary>拼成最终字节流</summary>
    public byte[] Build()
    {
        var total = _nodes.Sum(static n => n.Length);
        var buffer = new byte[total];
        var offset = 0;
        foreach (var node in _nodes)
        {
            Buffer.BlockCopy(node, 0, buffer, offset, node.Length);
            offset += node.Length;
        }

        return buffer;
    }
}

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

        _nodes.Add(Gb18030.Instance.GetBytes((text ?? string.Empty) + "\n"));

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
        _nodes.Add(Gb18030.Instance.GetBytes(text + "\n"));
        _nodes.Add(EscPosCommands.FontB(false));

        return this;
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
    }

    /// <summary>弹钱箱：0 二号脚 / 1 五号脚</summary>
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

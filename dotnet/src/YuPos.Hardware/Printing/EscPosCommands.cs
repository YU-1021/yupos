namespace YuPos.Hardware.Printing;

/// <summary>对齐方式（对应 <c>ESC a n</c>）。</summary>
public enum TextAlign
{
    Left = 0,
    Center = 1,
    Right = 2
}

/// <summary>
/// ESC/POS 指令集（子集）。
///
/// <para>
/// <b>这里的每个字节都必须与旧版 Node 的 <c>escpos.js</c> 逐字一致</b> ——
/// 小票是给顾客看的实物，多一个字节就多一行空白、少一个字节就切不断纸，
/// 而这些问题在开发机上完全看不出来（要实机才炸）。
/// </para>
///
/// <para>
/// 串口/网口/并口打印机的指令集都兼容这几个，所以只实现项目真正用到的部分：
/// 初始化、汉字模式、对齐、字号、加粗、走纸、切纸、钱箱、条码。
/// </para>
/// </summary>
public static class EscPosCommands
{
    private const byte ESC = 0x1b;
    private const byte GS = 0x1d;
    private const byte FS = 0x1c;

    /// <summary>初始化打印机</summary>
    public static readonly byte[] Init = [ESC, 0x40];

    /// <summary>开启汉字模式（中文机必须发，否则汉字按单字节解析成乱码）</summary>
    public static readonly byte[] ChineseModeOn = [FS, 0x26];

    /// <summary>全切纸</summary>
    public static readonly byte[] CutFull = [GS, 0x56, 0x41, 0x00];

    /// <summary>半切纸（保留一点连接，便于撕）</summary>
    public static readonly byte[] CutHalf = [GS, 0x56, 0x42, 0x00];

    /// <summary>钱箱脉冲（2 号脚）</summary>
    public static readonly byte[] CashDrawerPin2 = [ESC, 0x70, 0x00, 0x19, 0xfa];

    /// <summary>钱箱脉冲（5 号脚）</summary>
    public static readonly byte[] CashDrawerPin5 = [ESC, 0x70, 0x01, 0x19, 0xfa];

    /// <summary>走纸 n 行（限制 1~8，与旧版一致的边界）</summary>
    public static byte[] Feed(int lines = 1)
    {
        var n = Math.Clamp(lines, 1, 8);
        var bytes = new byte[n];
        Array.Fill(bytes, (byte)0x0a);
        return bytes;
    }

    /// <summary>对齐：<c>ESC a n</c></summary>
    public static byte[] Align(TextAlign align) => [ESC, 0x61, (byte)((int)align & 0x03)];

    /// <summary>
    /// 字号：<c>GS ! n</c>。bit0-2 为高度倍数-1，bit4-6 为宽度倍数-1。
    /// </summary>
    /// <remarks>
    /// <c>0x00</c> 正常 / <c>0x01</c> 双高 / <c>0x10</c> 双宽 / <c>0x11</c> 双倍（常用的标题字号）。
    /// </remarks>
    public static byte[] TextSize(byte n) => [GS, 0x21, n];

    /// <summary>加粗开关：<c>ESC E n</c></summary>
    public static byte[] Bold(bool on) => [ESC, 0x45, on ? (byte)1 : (byte)0];

    /// <summary>
    /// 字体开关：<c>ESC M n</c>（0 = 字体 A，1 = 字体 B）。
    /// </summary>
    /// <remarks>
    /// <b>这是唯一能把字印小的办法</b>：<c>GS !</c> 只能放大不能缩小，
    /// 而字体 B 在多数热敏机上是更窄更小的字符集。
    /// 58mm 纸上要"小字标注"（比如优惠了多少）只能靠它。
    /// </remarks>
    public static byte[] FontB(bool on) => [ESC, 0x4d, on ? (byte)1 : (byte)0];

    /// <summary>
    /// Code128 条码（Function2 格式）。
    /// </summary>
    /// <remarks>
    /// 数据必须以 <c>{B</c> 开头：多数热敏打印机不带这个前缀会<b>静默跳过</b>条码，
    /// 不报错也不打印，很难排查。非 ASCII 字符会被剔除（条码只支持可见 ASCII）。
    /// </remarks>
    public static byte[] Barcode128(string? content, byte height = 60, byte width = 2, byte hri = 2)
    {
        var ascii = new string((content ?? string.Empty)
            .Where(c => c >= 0x20 && c <= 0x7e)
            .Take(30)
            .ToArray());

        if (ascii.Length == 0)
        {
            return [];
        }

        var data = new byte[2 + ascii.Length];
        data[0] = (byte)'{';
        data[1] = (byte)'B';
        for (var i = 0; i < ascii.Length; i++)
        {
            data[i + 2] = (byte)ascii[i];
        }

        return
        [
            GS, 0x68, height,
            GS, 0x77, width,
            GS, 0x48, hri,
            GS, 0x6b, 0x49, (byte)data.Length,
            .. data
        ];
    }
}

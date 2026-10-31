using System.Globalization;
using System.Text;

namespace YuPos.Hardware.Printing;

/// <summary>
/// 把 ESC/POS 字节流翻译成人类可读的指令清单。
///
/// <para>
/// 用途：模拟打印写出的 <c>.txt</c> 里会附上这份清单。
/// 没有真机时，靠它排查"指令发对了没有"（例如切纸指令有没有、字号是不是双倍、
/// 汉字模式开了没有）。这些在纸上看不出来，只能看字节。
/// </para>
///
/// <para>
/// 输出格式与旧版 Node 的 <c>describeEscpos</c> 保持一致，
/// 便于拿新旧两版写出的 txt 直接对照。
/// </para>
/// </summary>
public static class EscPosTrace
{
    private const byte Esc = 0x1b;
    private const byte Gs = 0x1d;
    private const byte Fs = 0x1c;

    public static IReadOnlyList<string> Describe(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        var raw = new List<string>();
        var text = new StringBuilder();
        var i = 0;

        void FlushText()
        {
            if (text.Length == 0)
            {
                return;
            }

            raw.Add($"  [文本] {text}");
            text.Clear();
        }

        while (i < buffer.Length)
        {
            var b = buffer[i];

            if (b == Esc)
            {
                FlushText();
                var n = i + 1 < buffer.Length ? buffer[i + 1] : (byte)0;
                switch (n)
                {
                    case 0x40:
                        raw.Add("  [指令] 初始化打印机 ESC @");
                        i += 2;
                        break;
                    case 0x61:
                        var align = buffer[i + 2] switch { 0 => "左", 1 => "中", 2 => "右", var x => x.ToString(CultureInfo.InvariantCulture) };
                        raw.Add($"  [指令] 对齐 {align}  ESC a {buffer[i + 2]}");
                        i += 3;
                        break;
                    case 0x45:
                        raw.Add($"  [指令] {(buffer[i + 2] != 0 ? "加粗开" : "加粗关")}  ESC E {buffer[i + 2]}");
                        i += 3;
                        break;
                    case 0x70:
                        raw.Add($"  [指令] 弹钱箱  ESC p {buffer[i + 2]} {buffer[i + 3]} {buffer[i + 4]}");
                        i += 5;
                        break;
                    default:
                        raw.Add($"  [指令] 未知 ESC {Hex(n, At(buffer, i + 2))}");
                        i += 3;
                        break;
                }

                continue;
            }

            if (b == Gs)
            {
                FlushText();
                var n = i + 1 < buffer.Length ? buffer[i + 1] : (byte)0;
                switch (n)
                {
                    case 0x21:
                        raw.Add($"  [指令] 字号 {(buffer[i + 2] == 0 ? "正常" : $"0x{buffer[i + 2]:x}")}  GS ! {buffer[i + 2]}");
                        i += 3;
                        break;
                    case 0x56:
                        raw.Add($"  [指令] 切纸 {(buffer[i + 2] == 0x41 ? "全切" : "半切")}  GS V");
                        i += 4;
                        break;
                    case 0x6b:
                        raw.Add($"  [指令] 条码 Code128（数据长度 {buffer[i + 3]}）");
                        i += 4 + buffer[i + 3];
                        break;
                    case 0x68 or 0x77 or 0x48:
                        raw.Add($"  [指令] 条码设置 GS {n:x} {buffer[i + 2]}");
                        i += 3;
                        break;
                    default:
                        raw.Add($"  [指令] 未知 GS {Hex(n, At(buffer, i + 2))}");
                        i += 3;
                        break;
                }

                continue;
            }

            if (b == Fs)
            {
                FlushText();
                raw.Add($"  [指令] 汉字模式 FS {(i + 1 < buffer.Length ? buffer[i + 1] : 0):x}");
                i += 2;
                continue;
            }

            if (b == 0x0a)
            {
                FlushText();
                raw.Add("  [换行]");
                i += 1;
                continue;
            }

            // 普通字节：累积到下一个控制字节，再按 GB18030 解码
            var start = i;
            while (i < buffer.Length && buffer[i] != Esc && buffer[i] != Gs && buffer[i] != Fs && buffer[i] != 0x0a)
            {
                i++;
            }

            text.Append(Gb18030.Instance.GetString(buffer, start, i - start));
        }

        FlushText();

        // 连续换行折叠成一条，避免清单太长
        var merged = new List<string>();
        var pendingNewlines = 0;
        foreach (var line in raw)
        {
            if (line == "  [换行]")
            {
                pendingNewlines++;
                continue;
            }

            if (pendingNewlines > 0)
            {
                merged.Add($"  [换行 ×{pendingNewlines}]");
                pendingNewlines = 0;
            }

            merged.Add(line);
        }

        if (pendingNewlines > 0)
        {
            merged.Add($"  [换行 ×{pendingNewlines}]");
        }

        return merged;
    }

    private static byte? At(byte[] buffer, int index) => index < buffer.Length ? buffer[index] : null;

    private static string Hex(byte first, byte? second)
    {
        var parts = new List<string> { first.ToString("x", CultureInfo.InvariantCulture) };
        if (second is { } s)
        {
            parts.Add(s.ToString("x", CultureInfo.InvariantCulture));
        }

        return string.Join(' ', parts);
    }
}

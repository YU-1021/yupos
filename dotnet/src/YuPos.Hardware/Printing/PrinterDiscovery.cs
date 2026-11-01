using System.Runtime.InteropServices;

namespace YuPos.Hardware.Printing;

/// <summary>
/// 列出本机已安装的打印机。
///
/// <para>
/// <b>为什么直接调 winspool 而不是用 System.Drawing</b>：
/// 后者要额外引 <c>System.Drawing.Common</c> 包，而我们发数据本来就走 winspool
/// （见 <see cref="RawPrinter"/>），枚举也从同一个地方来最一致，
/// 不用为"读个名字"多背一个依赖。
/// </para>
///
/// <para>
/// 用的是 <c>PRINTER_INFO_4</c>（只含名称与服务器），够用且结构简单；
/// 更详细的信息（端口、驱动、状态）在装机时用不到。
/// </para>
/// </summary>
public static class PrinterDiscovery
{
    /// <summary>本机 + 已连接的网络打印机</summary>
    private const int PrinterEnumLocal = 0x00000002;
    private const int PrinterEnumConnections = 0x00000004;

    /// <summary>PRINTER_INFO_4 对应的层级</summary>
    private const int InfoLevel4 = 4;

    /// <summary>
    /// 列出打印机名（已排序）。
    /// </summary>
    /// <returns>打印机名数组；枚举失败时返回空数组而不是抛异常 ——
    /// 打印机列表取不到不该让设置页打不开，页面上给一句提示即可。</returns>
    public static IReadOnlyList<string> List()
    {
        try
        {
            var flags = PrinterEnumLocal | PrinterEnumConnections;

            _ = EnumPrinters(flags, null, InfoLevel4, IntPtr.Zero, 0, out var needed, out _);
            if (needed <= 0)
            {
                return [];
            }

            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!EnumPrinters(flags, null, InfoLevel4, buffer, needed, out _, out var returned))
                {
                    return [];
                }

                var names = new List<string>(returned);
                var size = Marshal.SizeOf<PrinterInfo4>();

                for (var i = 0; i < returned; i++)
                {
                    var item = Marshal.PtrToStructure<PrinterInfo4>(buffer + (i * size));
                    var name = Marshal.PtrToStringUni(item.PrinterName);

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name);
                    }
                }

                return [.. names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (DllNotFoundException)
        {
            return [];
        }
        catch (EntryPointNotFoundException)
        {
            return [];
        }
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrinters(
        int flags,
        string? name,
        int level,
        IntPtr buffer,
        int bufferSize,
        out int bytesNeeded,
        out int countReturned);

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4
    {
        public IntPtr PrinterName;
        public IntPtr ServerName;
        public uint Attributes;
    }
}

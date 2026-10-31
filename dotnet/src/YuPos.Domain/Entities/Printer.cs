namespace YuPos.Domain.Entities;

/// <summary>打印机用途。</summary>
public static class PrinterUsage
{
    /// <summary>前台小票机：顾客小票、出菜单、加菜单</summary>
    public const string Receipt = "receipt";

    /// <summary>厨房打印机：厨房单（首单 / 加菜单 / 退菜单）</summary>
    public const string Kitchen = "kitchen";
}

/// <summary>
/// 打印机。对应表 <c>printer</c>。
/// </summary>
public sealed class Printer
{
    public long Id { get; set; }

    /// <summary>Windows 打印机名（RAW 投递时用的就是这个名字）</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>用途，见 <see cref="PrinterUsage"/></summary>
    public string Usage { get; set; } = PrinterUsage.Kitchen;

    /// <summary>纸宽列数：58mm=32 列 / 80mm=48 列。排版与截断都依赖它</summary>
    public long PaperCols { get; set; } = 32;

    /// <summary>切纸方式：0 全切 / 1 半切</summary>
    public long CutMode { get; set; }

    /// <summary>是否该用途下的默认打印机</summary>
    public bool IsDefault { get; set; }

    public bool IsEnabled { get; set; } = true;

    public string? Remark { get; set; }

    public string CreatedAt { get; set; } = string.Empty;

    public string? UpdatedAt { get; set; }
}

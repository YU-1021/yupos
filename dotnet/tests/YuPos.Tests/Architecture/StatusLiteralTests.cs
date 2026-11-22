using System.Text.RegularExpressions;
using YuPos.Tests.Ui;

namespace YuPos.Tests.Architecture;

/// <summary>
/// 状态取值不许写成裸字面量。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要一条测试来管这件事</b>：<c>"SUCCESS"</c> 这个字符串在这套系统里
/// 同时是三样完全不同的东西 —— 微信的 <c>return_code</c>（只代表通信成功）、
/// 微信的 <c>result_code</c>（业务受理成功）、微信的 <c>trade_state</c>（钱到账了）。
/// 三者值一样，含义不一样。混着用的时候，
/// "拿 return_code 当支付成功"就是**没付款显示已付款** ——
/// 这类事故在本项目真实发生过，且编译器一个字都不会提醒。
/// </para>
/// <para>
/// 所以状态取值统一走具名常量（<see cref="YuPos.Domain.Payments.WxReturnCode"/> /
/// <see cref="YuPos.Domain.Payments.WxTradeState"/> / <c>PayStatus</c> / <c>OrderStatus</c>）。
/// 这条测试扫源码，发现裸字面量就红。
/// </para>
/// </remarks>
public class StatusLiteralTests
{
    /// <summary>
    /// 允许出现字面量的文件 —— 只有"常量定义处"。
    /// 新增定义时把它加进来，而不是把它从规则里放出去。
    /// </summary>
    private static readonly string[] DefinitionFiles =
    [
        "WxProtocol.cs",      // WxReturnCode / WxTradeState 的定义
        "PayTransaction.cs",  // PayStatus 的定义
        "PrintTicket.cs",     // TicketStatus 的定义
        "Order.cs",           // OrderStatus 的定义
        "OrderItem.cs"        // ChangeType / ItemStatus 的定义
    ];

    [Fact]
    public void 支付状态不许写成裸字面量()
    {
        var offenders = Scan("\"SUCCESS\"");

        Assert.True(
            offenders.Count == 0,
            "这些地方的 SUCCESS 写成了字面量，请改用 WxReturnCode.Success / "
            + "WxTradeState.Success / PayStatus.Success：\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void 订单状态不许写成裸字面量()
    {
        var offenders = Scan("\"PENDING\"", "\"PAID\"", "\"CANCELLED\"", "\"VOID\"");

        Assert.True(
            offenders.Count == 0,
            "这些地方的订单状态写成了字面量，请改用 OrderStatus 常量：\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>扫 <c>dotnet/src</c> 下的源码行，返回命中位置</summary>
    private static List<string> Scan(params string[] literals)
    {
        var sourceRoot = Path.Combine(RepoPaths.Root, "dotnet", "src");
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (DefinitionFiles.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = StripComments(lines[i]);
                if (literals.Any(literal => code.Contains(literal, StringComparison.Ordinal)))
                {
                    offenders.Add($"{Path.GetRelativePath(sourceRoot, file)}:{i + 1}  {lines[i].Trim()}");
                }
            }
        }

        return offenders;
    }

    /// <summary>
    /// 去掉注释再判断 —— 注释里会举例写 <c>"SUCCESS"</c>，
    /// 不剥掉就会把说明文字当成违规（踩过）。
    /// </summary>
    private static string StripComments(string line) =>
        Regex.Replace(Regex.Replace(line, @"/\*.*?\*/", string.Empty), @"//.*$", string.Empty);
}

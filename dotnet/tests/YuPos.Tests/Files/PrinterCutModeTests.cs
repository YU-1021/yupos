using System.Text.Json.Nodes;
using YuPos.Data.Files;
using YuPos.Hardware.Printing.Templates;

namespace YuPos.Tests.Files;

/// <summary>
/// 打印机「切纸方式」的读写与旧配置兼容。
/// </summary>
/// <remarks>
/// <para>
/// 现场那台 80mm 佳博**没有**每个任务自动切纸（店主 2026-11-21 报的：
/// 一晚上的单连成一条）。现在每张厨房单末尾显式发 <c>GS V A 00</c>，
/// 并且切纸方式可配（全切 / 半切 / 不切）—— 纸太厚时全切会卡刀。
/// </para>
/// <para>
/// <b>兼容点是真会炸的地方</b>：<c>cutMode</c> 早先是数字（0 全切 / 1 半切），
/// 现场配置里就是 <c>"cutMode": 0</c>。改成字符串后如果直接反序列化，
/// 数字会让整个 <c>app-config.json</c> 解析失败 → 回退默认值 → 店主登记的打印机全丢。
/// </para>
/// </remarks>
public class PrinterCutModeTests
{
    [Fact]
    public void 默认配置的打印机是全切()
    {
        var document = AppConfigFile.DefaultDocument();

        Assert.All(
            document.Printers,
            p => Assert.Equal(
                KitchenSlipTemplate.CutMode.Full,
                KitchenSlipTemplate.CutMode.Normalize(p.CutMode)));
    }

    /// <summary>切纸方式存进文件、再读回来不丢。</summary>
    [Fact]
    public void 切纸方式能存能读()
    {
        var document = AppConfigFile.DefaultDocument();

        var changed = document with
        {
            Printers =
            [
                .. document.Printers.Select(p => p with { CutMode = KitchenSlipTemplate.CutMode.Partial })
            ]
        };

        var text = AppConfigFile.Serialize(changed);
        var parsed = AppConfigFile.Parse(text);

        Assert.All(
            parsed.Printers,
            p => Assert.Equal(KitchenSlipTemplate.CutMode.Partial, p.CutMode));
    }

    /// <summary>
    /// **旧配置里 <c>cutMode</c> 是数字**（0 全切 / 1 半切），不能因此让整份配置读不出来。
    /// </summary>
    [Fact]
    public void 旧的数字切纸方式仍能读()
    {
        var json = AppConfigFile.Serialize(AppConfigFile.DefaultDocument());
        var root = JsonNode.Parse(json)!.AsObject();

        // 加一台厨房机，cutMode 用旧版的数字写法
        root["printers"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = 1,
                ["name"] = "GP-80 厨房",
                ["usage"] = "kitchen",
                ["paperCols"] = 48,
                ["cutMode"] = 1,          // 旧版写的是数字：1 = 半切
                ["isDefault"] = true,
                ["isEnabled"] = true
            }
        };

        var parsed = AppConfigFile.Parse(root.ToJsonString());

        // 读得出来，而且数字 1 表示半切
        Assert.Equal(
            KitchenSlipTemplate.CutMode.Partial,
            KitchenSlipTemplate.CutMode.Normalize(parsed.Printers[0].CutMode));
    }

    /// <summary>认不出的值回落全切，不会把厨房单变成"不切"。</summary>
    [Theory]
    [InlineData("full", "full")]
    [InlineData("partial", "partial")]
    [InlineData("none", "none")]
    [InlineData("0", "full")]
    [InlineData("1", "partial")]
    [InlineData("", "full")]
    [InlineData(null, "full")]
    [InlineData("随便写的", "full")]
    public void 切纸方式收敛规则(string? input, string expected) =>
        Assert.Equal(expected, KitchenSlipTemplate.CutMode.Normalize(input));
}

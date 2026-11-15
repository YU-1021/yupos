using System.Text.Json.Nodes;
using YuPos.Data.Files;
using YuPos.Domain;

namespace YuPos.Tests.Files;

/// <summary>
/// 导入校验（审计 A21 / A22）：配置文件不再接受"能让程序进不去"的内容。
/// </summary>
/// <remarks>
/// <para>
/// 这些约束原本只写在**界面**那一侧（新增桌台/操作员时校验），
/// 而导入走的是 <see cref="AppConfigFile.Parse"/>，一条都没查。
/// 于是"导入一份 operators 为空的配置"就能把所有人挡在门外 ——
/// 而 <c>SignIn</c> 的报错还让人"删除数据库文件"，删除毫无作用（操作员在配置文件里）。
/// </para>
/// <para>
/// 反向验证点：删掉 Parse 里对应的检查，本文件逐条变红。
/// </para>
/// </remarks>
public class ConfigValidationTests
{
    /// <summary>默认配置本身必须能过校验（别把正常文件拦掉）</summary>
    [Fact]
    public void 默认配置能通过校验()
    {
        var json = AppConfigFile.Serialize(AppConfigFile.DefaultDocument());

        var parsed = AppConfigFile.Parse(json);

        Assert.NotEmpty(parsed.Tables);
        Assert.NotEmpty(parsed.Operators);
        Assert.Contains(parsed.Operators, o => o.IsEnabled);
    }

    [Fact]
    public void 没有启用的操作员时拒绝导入()
    {
        var json = Mutate(root =>
        {
            foreach (var op in root["operators"]!.AsArray())
            {
                op!["isEnabled"] = false;
            }
        });

        var ex = Assert.Throws<DomainValidationException>(() => AppConfigFile.Parse(json));

        Assert.Contains("没有一个启用的操作员", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 空的格式版本被拒()
    {
        var json = Mutate(root => root["format"] = 0);

        var ex = Assert.Throws<DomainValidationException>(() => AppConfigFile.Parse(json));

        Assert.Contains("格式版本", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 桌名带空格被拒()
    {
        var json = Mutate(root => root["tables"]![0]!["name"] = "A 1");

        var ex = Assert.Throws<DomainValidationException>(() => AppConfigFile.Parse(json));

        Assert.Contains("桌台「A 1」不合法", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 桌名超长（>8 字）也要拒 —— 否则"管理页建得出来、点单页开不了台"。
    /// </summary>
    [Fact]
    public void 桌名超长被拒()
    {
        var json = Mutate(root => root["tables"]![0]!["name"] = "包间VIP8888");

        var ex = Assert.Throws<DomainValidationException>(() => AppConfigFile.Parse(json));

        Assert.Contains("不合法", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 不认识的角色被拒()
    {
        var json = Mutate(root => root["operators"]![0]!["role"] = "boss");

        var ex = Assert.Throws<DomainValidationException>(() => AppConfigFile.Parse(json));

        Assert.Contains("角色", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 一万字的菜名会被打进小票与厨房单 —— 导入这条路必须和界面用同一个上限。
    /// </summary>
    [Fact]
    public void 超长菜名被拒()
    {
        var document = MenuFile.DefaultDocument();
        var root = JsonNode.Parse(MenuFile.Serialize(document))!.AsObject();
        root["dishes"]![0]!["name"] = new string('菜', 200);

        var ex = Assert.Throws<DomainValidationException>(
            () => MenuFile.Parse(root.ToJsonString()));

        Assert.Contains("名字太长", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 超长单位被拒()
    {
        var document = MenuFile.DefaultDocument();
        var root = JsonNode.Parse(MenuFile.Serialize(document))!.AsObject();
        root["dishes"]![0]!["unit"] = "很长很长的单位";

        var ex = Assert.Throws<DomainValidationException>(
            () => MenuFile.Parse(root.ToJsonString()));

        Assert.Contains("单位太长", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 菜单格式版本为零被拒()
    {
        var document = MenuFile.DefaultDocument();
        var root = JsonNode.Parse(MenuFile.Serialize(document))!.AsObject();
        root["format"] = 0;

        var ex = Assert.Throws<DomainValidationException>(
            () => MenuFile.Parse(root.ToJsonString()));

        Assert.Contains("格式版本", ex.Message, StringComparison.Ordinal);
    }

    private static string Mutate(Action<JsonObject> change)
    {
        var json = AppConfigFile.Serialize(AppConfigFile.DefaultDocument());
        var root = JsonNode.Parse(json)!.AsObject();

        change(root);

        return root.ToJsonString();
    }
}

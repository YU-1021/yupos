using YuPos.Domain.Runtime;

namespace YuPos.Tests.Runtime;

/// <summary>
/// 运行模式派生规则。对应旧版 <c>shared/config.mjs</c> 的
/// <c>normalizeMode</c> / <c>inferMode</c> / <c>applyMode</c>，以及自检里的模式切换断言。
/// </summary>
public class AppModeTests
{
    [Theory]
    [InlineData("prod", "prod")]
    [InlineData("dev", "dev")]
    [InlineData("DEV", "prod")]      // 大小写敏感：不认就按生产（安全默认）
    [InlineData(null, "prod")]
    [InlineData("", "prod")]
    [InlineData("simulate", "prod")] // 未知值按生产
    public void 归一化只认dev其余按生产(string? input, string expected)
    {
        Assert.Equal(expected, AppMode.Normalize(input));
    }

    [Theory]
    [InlineData("dev", "模拟模式")]
    [InlineData("prod", "生产模式")]
    [InlineData(null, "生产模式")]
    public void 界面文案(string? input, string expected)
    {
        Assert.Equal(expected, AppMode.ToText(input));
    }

    [Theory]
    [InlineData("prod", "prod")]
    [InlineData("dev", "dev")]
    public void 显式模式直接采用(string explicitMode, string expected)
    {
        // 即使两个旧开关都关着，显式 dev 也认
        Assert.Equal(expected, AppMode.Infer(explicitMode, payMock: false, printerSimulate: false));
    }

    /// <summary>
    /// 兼容从旧版升级：老配置里可能只有"支付模拟/打印模拟"两个开关，没有 app.mode。
    /// 任一开着就按模拟，避免升级后突然对真实设备下手。
    /// </summary>
    [Theory]
    [InlineData(true, false, "dev")]
    [InlineData(false, true, "dev")]
    [InlineData(true, true, "dev")]
    [InlineData(false, false, "prod")]
    public void 无显式模式时按旧开关推断(bool payMock, bool printerSimulate, string expected)
    {
        Assert.Equal(expected, AppMode.Infer(null, payMock, printerSimulate));
    }

    [Fact]
    public void 生产模式派生真实支付与真实打印()
    {
        var effects = AppMode.Derive("prod");

        Assert.Equal(AppMode.Prod, effects.Mode);
        Assert.False(effects.WxPayMock);
        Assert.True(effects.WxPayEnabled);
        Assert.False(effects.PrinterSimulate);
        Assert.False(effects.IsDev);
        Assert.Equal("生产模式", effects.Text);
    }

    [Fact]
    public void 模拟模式派生假支付与假打印()
    {
        var effects = AppMode.Derive("dev");

        Assert.Equal(AppMode.Dev, effects.Mode);
        Assert.True(effects.WxPayMock);
        Assert.False(effects.WxPayEnabled);
        Assert.True(effects.PrinterSimulate);
        Assert.True(effects.IsDev);
        Assert.Equal("模拟模式", effects.Text);
    }

    [Fact]
    public void 未知模式按生产派生_宁可拦住也不要假装在收款()
    {
        var effects = AppMode.Derive("乱写的值");

        Assert.Equal(AppMode.Prod, effects.Mode);
        Assert.False(effects.WxPayMock);
        Assert.False(effects.PrinterSimulate);
    }

    /// <summary>
    /// 三个派生开关必须始终自洽：模拟 ⇔ 假支付 + 假打印 + 不启用真实扣款。
    /// 任何组合被破坏都意味着"以为在模拟、其实扣了真钱"这类事故。
    /// </summary>
    [Theory]
    [InlineData("prod")]
    [InlineData("dev")]
    [InlineData(null)]
    [InlineData("随便")]
    public void 派生开关始终自洽(string? mode)
    {
        var e = AppMode.Derive(mode);

        Assert.Equal(e.IsDev, e.WxPayMock);
        Assert.Equal(e.IsDev, e.PrinterSimulate);
        Assert.Equal(!e.IsDev, e.WxPayEnabled);

        // 真实扣款与假通道不能同时成立
        Assert.False(e.WxPayMock && e.WxPayEnabled);
    }
}

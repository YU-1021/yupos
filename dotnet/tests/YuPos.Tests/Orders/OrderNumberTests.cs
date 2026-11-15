using YuPos.Domain;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 单号生成与解析。对应旧版 <c>ids.js</c> 与冒烟测试"订单号生成"一节。
/// </summary>
public class OrderNumberTests
{
    [Fact]
    public void 生成规则为前缀加日期加四位序号()
    {
        Assert.Equal("Y20261031-0001", OrderNumber.Build("2026-10-31", 1));
        Assert.Equal("Y20261031-0042", OrderNumber.Build("2026-10-31", 42));
    }

    [Fact]
    public void 序号不足四位补零_超过四位不截断()
    {
        Assert.Equal("Y20261031-0007", OrderNumber.Build("2026-10-31", 7));
        Assert.Equal("Y20261031-12345", OrderNumber.Build("2026-10-31", 12345));
    }

    [Fact]
    public void 序号小于一按一处理()
    {
        Assert.Equal("Y20261031-0001", OrderNumber.Build("2026-10-31", 0));
        Assert.Equal("Y20261031-0001", OrderNumber.Build("2026-10-31", -5));
    }

    [Fact]
    public void 自定义前缀()
    {
        Assert.Equal("A20261031-0001", OrderNumber.Build("2026-10-31", 1, "A"));
        Assert.Equal("20261031-0001", OrderNumber.Build("2026-10-31", 1, string.Empty));
    }

    [Fact]
    public void 解析回日期与序号()
    {
        var parts = OrderNumber.Parse("Y20261031-0007");

        Assert.NotNull(parts);
        Assert.Equal("Y", parts.Value.Prefix);
        Assert.Equal("2026-10-31", parts.Value.Date);
        Assert.Equal(7, parts.Value.Seq);
    }

    [Fact]
    public void 生成与解析互为逆运算()
    {
        for (var seq = 1; seq <= 20; seq++)
        {
            var orderNo = OrderNumber.Build("2026-10-31", seq);
            var parts = OrderNumber.Parse(orderNo);

            Assert.NotNull(parts);
            Assert.Equal("2026-10-31", parts.Value.Date);
            Assert.Equal(seq, parts.Value.Seq);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Y20261031")]          // 没有序号段
    [InlineData("Y2026103-0001")]      // 日期不足 8 位
    [InlineData("Y202610311-0001")]    // 日期超 8 位
    [InlineData("Y20261031-")]         // 序号为空
    [InlineData("Y20261031-ABCD")]     // 序号非数字
    [InlineData("Y20261031-1234567")]  // 序号超 6 位
    public void 格式不符返回空而不抛异常(string? orderNo)
    {
        Assert.Null(OrderNumber.Parse(orderNo));
    }

    [Fact]
    public void 转微信商户单号时剔除非允许字符并截断()
    {
        Assert.Equal("Y20261031-0001", OrderNumber.ToOutTradeNo("Y20261031-0001"));
        // 中文与空格会被剔除
        Assert.Equal("Y20261031-0001", OrderNumber.ToOutTradeNo("Y20261031-0001 桌号一"));
        Assert.Equal(32, OrderNumber.ToOutTradeNo(new string('A', 40)).Length);
    }

    [Fact]
    public void 转微信商户单号时处理空值()
    {
        Assert.Equal(string.Empty, OrderNumber.ToOutTradeNo(null));
        Assert.Equal(string.Empty, OrderNumber.ToOutTradeNo(""));
    }
}

/// <summary>
/// 桌号规范化与排序。对应旧版 <c>order-input.js</c> 与冒烟测试"桌号规范化"一节。
/// </summary>
public class TableNumberTests
{
    [Theory]
    [InlineData("1", "1")]
    [InlineData(" 12 ", "12")]
    [InlineData("0001", "0001")]
    [InlineData("9999", "9999")]
    [InlineData("A3", "A3")]
    [InlineData("包间1", "包间1")]
    [InlineData("外摆01", "外摆01")]
    public void 合法桌号规范化后保留原串(string input, string expected)
    {
        Assert.Equal(expected, TableNumber.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void 空桌号表示打包带走(string? input)
    {
        Assert.Null(TableNumber.Normalize(input));
    }

    [Theory]
    [InlineData("12 3")]        // 中间有空格
    [InlineData("包间 1")]       // 中文也要拦（按桌统计会把它们当两张桌）
    [InlineData("123456789")]   // 超过 8 个字
    public void 非法桌号被拒绝(string input)
    {
        var ex = Assert.Throws<DomainValidationException>(() => TableNumber.Normalize(input));
        Assert.Contains("桌号", ex.Message, StringComparison.Ordinal);
    }

    /// <remarks>
    /// 2026-11-15 放宽：桌台管理页允许把桌叫「包间1」，程序默认数据里就有「包间1」~「包间4」。
    /// 原来"只允许纯数字"的规则让那四个桌一点就报错 —— 错的是规则，不是桌名。
    /// </remarks>
    [Theory]
    [InlineData("A1")]
    [InlineData("一楼")]
    [InlineData("包间4")]
    public void 文本桌号是合法的(string input)
    {
        Assert.Equal(input, TableNumber.Normalize(input));
    }

    [Fact]
    public void 桌号排序按数字而不是字符串()
    {
        // 这正是限定纯数字的原因：字符串排序会把 "12" 排到 "2" 前面
        var sorted = new[] { "12", "2", "3", "10" }
            .OrderBy(TableNumber.SortKey)
            .ToArray();

        Assert.Equal(["2", "3", "10", "12"], sorted);
    }

    [Fact]
    public void 打包桌号排在最后()
    {
        string?[] tables = ["2", null, "1"];
        var sorted = tables.OrderBy(TableNumber.SortKey).ToArray();

        string?[] expected = ["1", "2", null];
        Assert.Equal(expected, sorted);
    }

    [Fact]
    public void 展示文案区分桌号与打包()
    {
        Assert.Equal("6 号桌", TableNumber.Display("6"));
        Assert.Equal("包间1", TableNumber.Display("包间1"));
        Assert.Equal("打包带走", TableNumber.Display(null));
        Assert.Equal("打包带走", TableNumber.Display("  "));
    }
}

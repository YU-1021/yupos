using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;

namespace YuPos.Tests.Orders;

/// <summary>
/// 订单状态机。对应旧版 <c>order.ipc.js</c> 的状态校验与"只能改待支付单"的规则。
/// </summary>
public class OrderStateMachineTests
{
    private static Order MakeOrder(string status) => new()
    {
        Id = 1,
        OrderNo = "Y20261031-0001",
        TotalCent = 1000,
        Status = status,
        CreatedAt = "2026-10-31 12:00:00"
    };

    [Theory]
    [InlineData(OrderStatus.Pending, OrderStatus.Paid)]
    [InlineData(OrderStatus.Pending, OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Paid, OrderStatus.Making)]
    [InlineData(OrderStatus.Paid, OrderStatus.Done)]
    [InlineData(OrderStatus.Making, OrderStatus.Done)]
    public void 合法迁移不抛异常(string from, string to)
    {
        Assert.True(OrderStateMachine.CanTransition(from, to));
        OrderStateMachine.EnsureCanTransition(from, to); // 不抛即通过
    }

    [Theory]
    [InlineData(OrderStatus.Paid, OrderStatus.Pending)]      // 已收款不能退回待支付
    [InlineData(OrderStatus.Cancelled, OrderStatus.Pending)] // 已作废不能复活
    [InlineData(OrderStatus.Cancelled, OrderStatus.Paid)]
    [InlineData(OrderStatus.Making, OrderStatus.Pending)]
    [InlineData(OrderStatus.Done, OrderStatus.Paid)]         // 已完成是终态
    [InlineData(OrderStatus.Done, OrderStatus.Making)]
    [InlineData(OrderStatus.Pending, OrderStatus.Making)]    // 未收款不能直接进制作
    public void 非法迁移抛异常并带出来源与目标(string from, string to)
    {
        Assert.False(OrderStateMachine.CanTransition(from, to));

        var ex = Assert.Throws<InvalidOrderTransitionException>(
            () => OrderStateMachine.EnsureCanTransition(from, to));

        Assert.Equal(from, ex.From);
        Assert.Equal(to, ex.To);
        Assert.Equal("PAY_STATE_ERROR", ex.Code);
    }

    [Theory]
    [InlineData(OrderStatus.Done)]
    [InlineData(OrderStatus.Cancelled)]
    public void 已完成与已作废是终态(string status)
    {
        Assert.True(OrderStateMachine.IsTerminal(status));
    }

    [Theory]
    [InlineData(OrderStatus.Pending)]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Making)]
    public void 其它状态不是终态(string status)
    {
        Assert.False(OrderStateMachine.IsTerminal(status));
    }

    [Fact]
    public void 同状态迁移视为幂等()
    {
        // 重复点保存不该报错
        foreach (var status in OrderStateMachine.KnownStatuses)
        {
            Assert.True(OrderStateMachine.CanTransition(status, status));
        }
    }

    [Fact]
    public void 未知状态被拒绝()
    {
        var ex = Assert.Throws<DomainValidationException>(
            () => OrderStateMachine.EnsureCanTransition(OrderStatus.Pending, "WHATEVER"));

        Assert.Contains("未知的订单状态", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 只有待支付可以改单()
    {
        Assert.True(OrderStateMachine.IsEditable(OrderStatus.Pending));
        Assert.False(OrderStateMachine.IsEditable(OrderStatus.Paid));
        Assert.False(OrderStateMachine.IsEditable(OrderStatus.Making));
        Assert.False(OrderStateMachine.IsEditable(OrderStatus.Done));
        Assert.False(OrderStateMachine.IsEditable(OrderStatus.Cancelled));
    }

    [Fact]
    public void 待支付可改单不抛异常()
    {
        OrderStateMachine.EnsureEditable(MakeOrder(OrderStatus.Pending));
    }

    [Fact]
    public void 已收款改单被拒绝且文案说明要走退款撤销()
    {
        var ex = Assert.Throws<DomainStateException>(
            () => OrderStateMachine.EnsureEditable(MakeOrder(OrderStatus.Paid)));

        Assert.Contains("已收款", ex.Message, StringComparison.Ordinal);
        Assert.Contains("退款", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 已作废改单被拒绝且文案与已收款不同()
    {
        var ex = Assert.Throws<DomainStateException>(
            () => OrderStateMachine.EnsureEditable(MakeOrder(OrderStatus.Cancelled)));

        Assert.Contains("已作废", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 已知状态覆盖全部五种()
    {
        Assert.Equal(5, OrderStateMachine.KnownStatuses.Count);
        Assert.Contains(OrderStatus.Pending, OrderStateMachine.KnownStatuses);
        Assert.Contains(OrderStatus.Paid, OrderStateMachine.KnownStatuses);
        Assert.Contains(OrderStatus.Making, OrderStateMachine.KnownStatuses);
        Assert.Contains(OrderStatus.Done, OrderStateMachine.KnownStatuses);
        Assert.Contains(OrderStatus.Cancelled, OrderStateMachine.KnownStatuses);
    }
}

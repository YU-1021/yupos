namespace YuPos.App.Navigation;

/// <summary>
/// 进入点单页时带的信息。
/// </summary>
/// <remarks>
/// <para>
/// 点单页有两种用法，靠它区分：
/// </para>
/// <list type="bullet">
///   <item><b>新开台</b>：从桌台图点空闲桌进来，带桌名与人数，点完菜才落库；</item>
///   <item><b>加菜</b>：从桌台图点有客的桌进来，带已有订单 id，边点边追加到那张单上。</item>
/// </list>
///
/// <para>
/// 加菜模式<b>不提供删菜</b>：删（退）菜是"改已经发生的事"，
/// 统一收到收银页去做，那里才有完整的账目上下文与操作留痕。
/// 点单页只管往上加。
/// </para>
/// </remarks>
public sealed record OrderSession
{
    private OrderSession(string? tableName, long? orderId, long peopleCount)
    {
        TableName = tableName;
        OrderId = orderId;
        PeopleCount = peopleCount;
    }

    /// <summary>开新台时的桌名（加菜模式为 null）</summary>
    public string? TableName { get; }

    /// <summary>加菜模式下的订单 id（新开台为 null）</summary>
    public long? OrderId { get; }

    /// <summary>开台人数</summary>
    public long PeopleCount { get; }

    /// <summary>是否是"给已有订单加菜"</summary>
    public bool IsAddMode => OrderId is not null;

    /// <summary>新开一台</summary>
    public static OrderSession NewTable(string tableName, long peopleCount) =>
        new(tableName, null, peopleCount);

    /// <summary>给已有订单加菜</summary>
    public static OrderSession AddTo(long orderId) => new(null, orderId, 0);

    /// <summary>不带信息直接进点单页（导航栏点"主页"以外的入口，当作打包单）</summary>
    public static OrderSession Takeaway() => new(null, null, 0);
}

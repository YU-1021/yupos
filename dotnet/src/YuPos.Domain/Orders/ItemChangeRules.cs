namespace YuPos.Domain.Orders;

/// <summary>
/// 单行退款/退菜的目标与份数。
/// </summary>
/// <param name="Line">要退的那一行（必须来自同一张单）</param>
/// <param name="Qty">本次退几份；为空表示"全退"</param>
public readonly record struct VoidRequest(OrderLine Line, long? Qty);

/// <summary>
/// 改单（加菜 / 退菜 / 撤销退菜）的规则校验。
///
/// <para>
/// 抽成独立类型的理由：这些规则旧版散在 IPC 层，换个入口就会绕过。
/// 放在领域层后，界面、将来的平板端、脚本都必须走同一套判断。
/// </para>
/// </summary>
public static class ItemChangeRules
{
    /// <summary>
    /// 校验并归一化一次退菜请求，返回实际要退的份数。
    /// </summary>
    /// <exception cref="DomainValidationException">目标行是退菜留痕、已全部退掉、份数非法或越界</exception>
    public static long ValidateVoid(VoidRequest request)
    {
        var line = request.Line ?? throw new DomainNotFoundException("该菜品不在本单中");

        if (line.IsVoid)
        {
            throw new DomainValidationException("这是一条退菜留痕，不能再退");
        }

        var remaining = line.EffectiveQty;
        if (remaining <= 0)
        {
            throw new DomainValidationException("该菜品已全部退掉");
        }

        var qty = request.Qty ?? remaining;
        if (qty <= 0)
        {
            throw new DomainValidationException("退菜份数必须是正整数");
        }

        if (qty > remaining)
        {
            throw new DomainValidationException($"最多只能退 {remaining} 份");
        }

        return qty;
    }

    /// <summary>
    /// 在给定明细集合里按 id 找一行（找不到抛 NOT_FOUND，与旧版文案一致）。
    /// </summary>
    public static OrderLine RequireLine(OrderLineSet lineSet, long itemId)
    {
        ArgumentNullException.ThrowIfNull(lineSet);
        return lineSet.Lines.FirstOrDefault(l => l.Id == itemId)
               ?? throw new DomainNotFoundException("该菜品不在本单中");
    }

    /// <summary>
    /// 校验撤销退菜的目标。
    /// </summary>
    /// <exception cref="DomainValidationException">目标不是退菜留痕</exception>
    public static OrderLine RequireVoidRow(OrderLineSet lineSet, long itemId)
    {
        var line = RequireLine(lineSet, itemId);
        if (!line.IsVoid)
        {
            throw new DomainValidationException("只能撤销退菜记录");
        }

        return line;
    }

    /// <summary>
    /// 校验一个菜品数量是否合法（开单与加菜共用）。
    /// </summary>
    public static long ValidateQty(long qty)
    {
        if (qty <= 0)
        {
            throw new DomainValidationException("菜品数量必须是正整数");
        }

        return qty;
    }

    /// <summary>
    /// 校验临时自定义菜品（菜单里没有的菜）。
    /// </summary>
    public static void ValidateCustomItem(string? name, long priceCent, long qty)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainValidationException("临时菜品需要填写名称");
        }

        // **0 元菜一律拒收**：白送一份菜在账上完全看不出异常（明细里就是"炒饭 0.00"），
        // 收款、自校验、对账都不会报。真要优惠请用"实收填小"表达，别用 0 元菜。
        if (priceCent <= 0)
        {
            throw new DomainValidationException("临时菜品金额必须大于 0");
        }

        if (qty <= 0)
        {
            throw new DomainValidationException("临时菜品数量必须是正整数");
        }
    }

    /// <summary>
    /// 校验开单/加菜后的整单金额。
    /// </summary>
    public static void ValidateOrderTotal(long totalCent)
    {
        if (totalCent <= 0)
        {
            throw new DomainValidationException("订单金额必须大于 0");
        }
    }

    /// <summary>作废整单：必须填原因。</summary>
    public static string ValidateCancelReason(string? reason)
    {
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw new DomainValidationException("请填写作废原因");
        }

        return text;
    }
}

using YuPos.Domain.Entities;

namespace YuPos.Tests.Orders;

/// <summary>
/// 构造明细行的测试辅助。
///
/// <para>存在的意义：这些用例大量重复"造一行原始行/加菜行/退菜行"，
/// 每次手写全部字段既啰嗦又容易漏（漏了默认值就可能掩盖映射或计算错误）。
/// 这里把默认值固定下来，用例里只写"这次关心的那几个字段"。</para>
/// </summary>
internal static class Item
{
    /// <summary>原始行</summary>
    public static OrderItem Normal(
        long id,
        string dishName,
        long priceCent,
        long qty,
        long printedQty = 0,
        bool printKitchen = true,
        bool isCustom = false,
        long seq = 0,
        long? printedTicketId = null,
        string? categoryName = null)
    {
        return new OrderItem
        {
            Id = id,
            OrderId = 1,
            DishName = dishName,
            CategoryName = categoryName,
            PriceCent = priceCent,
            Qty = qty,
            AmountCent = priceCent * qty,
            PrintKitchen = printKitchen,
            PrintedQty = printedQty,
            IsCustom = isCustom,
            Seq = seq,
            PrintedTicketId = printedTicketId,
            ChangeType = ItemChangeType.Normal,
            CreatedAt = "2026-10-31 12:00:00"
        };
    }

    /// <summary>加菜行</summary>
    public static OrderItem Add(
        long id,
        string dishName,
        long priceCent,
        long qty,
        string? changedAt = "2026-10-31 12:05:00",
        bool printKitchen = true,
        long? printedTicketId = null,
        long? refItemId = null)
    {
        return new OrderItem
        {
            Id = id,
            OrderId = 1,
            DishName = dishName,
            PriceCent = priceCent,
            Qty = qty,
            AmountCent = priceCent * qty,
            PrintKitchen = printKitchen,
            ChangeType = ItemChangeType.Add,
            ChangeQty = qty,
            ChangedAt = changedAt,
            PrintedTicketId = printedTicketId,
            RefItemId = refItemId,
            CreatedAt = changedAt ?? "2026-10-31 12:05:00"
        };
    }

    /// <summary>退菜留痕行（指向被退的那一行）</summary>
    public static OrderItem Void(
        long id,
        long refItemId,
        string dishName,
        long priceCent,
        long qty,
        string? changedAt = "2026-10-31 12:10:00",
        bool printKitchen = true,
        long? printedTicketId = null)
    {
        return new OrderItem
        {
            Id = id,
            OrderId = 1,
            DishName = dishName,
            PriceCent = priceCent,
            Qty = qty,
            AmountCent = priceCent * qty,
            PrintKitchen = printKitchen,
            ChangeType = ItemChangeType.Void,
            ChangeQty = qty,
            RefItemId = refItemId,
            ChangedAt = changedAt,
            PrintedTicketId = printedTicketId,
            CreatedAt = changedAt ?? "2026-10-31 12:10:00"
        };
    }
}

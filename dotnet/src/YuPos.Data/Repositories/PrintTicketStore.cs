using YuPos.Domain.Entities;

namespace YuPos.Data.Repositories;

/// <summary>
/// 打印工单的**内存**仓库。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不落库</b>（用户 2026-11-14 定稿）：打印状态是过程数据 ——
/// "这张纸打没打成"，过一晚就没有追溯价值，不值得为它维护一张表、
/// 更不值得为它改库结构。业务数据（订单、支付、菜单）才进库。
/// </para>
/// <para>
/// <b>代价</b>：进程重启后队列清空，失败单不在了。所以页面上要写明
/// "只在本次运行期间保留"，让收银员当场把没出的纸补掉，而不是以为明天还能补。
/// </para>
/// <para>
/// <b>上限</b>：超过 <see cref="Capacity"/> 条丢最旧的。不设上限的话，
/// 一晚几百单会一直涨（每条还带着菜品快照 JSON），久了就是内存泄漏。
/// </para>
/// <para>
/// 线程安全：所有读写都在同一把锁里，<see cref="All"/> 返回副本，
/// 调用方遍历时不会被并发出单改到。
/// </para>
/// </remarks>
public sealed class PrintTicketStore
{
    /// <summary>最多保留多少条（约等于一晚的量级）</summary>
    public const int Capacity = 500;

    private readonly Lock _gate = new();
    private readonly List<PrintTicket> _items = [];
    private long _nextId = 1;

    /// <summary>进队；返回分配的 id。</summary>
    public long Insert(PrintTicket entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        lock (_gate)
        {
            entity.Id = _nextId++;

            _items.Add(entity);

            // 超上限时淘汰最旧的 —— **但绝不淘汰还没了结的**（待打印/失败/未确认）。
            // 那些是"少了哪张纸"的唯一凭据，被成功记录挤掉就等于把它悄悄扔了。
            while (_items.Count > Capacity)
            {
                var victim = _items.FindIndex(IsSettled);

                if (victim < 0)
                {
                    // 全都是待办：宁可超一点也不能丢待办
                    break;
                }

                _items.RemoveAt(victim);
            }

            return entity.Id;
        }
    }

    /// <summary>这张单是不是"已经了结、可以清掉"的（成功或人工标记不再打）</summary>
    private static bool IsSettled(PrintTicket ticket) =>
        ticket.Status is TicketStatus.Success or TicketStatus.Voided;

    /// <summary>按 id 取；不存在返回 null。</summary>
    public PrintTicket? GetByKey(object key)
    {
        if (key is not long id)
        {
            return null;
        }

        lock (_gate)
        {
            // **返回副本**：仓库的锁只保护列表结构，不保护实体字段。
            // 直接把活引用交出去，`Void`/`UpdateTicketStatus` 改状态时，
            // 别处正在遍历的那份快照会看到"改了一半"的状态。
            return _items.FirstOrDefault(t => t.Id == id)?.Clone();
        }
    }

    /// <summary>快照（副本，从上到下即从旧到新）。</summary>
    public IReadOnlyList<PrintTicket> All(int? limit = null)
    {
        lock (_gate)
        {
            var copy = _items.Select(t => t.Clone()).ToList();

            return limit is int n && n > 0 ? [.. copy.TakeLast(n)] : copy;
        }
    }

    /// <summary>按 id 覆盖更新；不存在返回 0。</summary>
    public int Update(PrintTicket entity, object key)
    {
        ArgumentNullException.ThrowIfNull(entity);

        if (key is not long id)
        {
            return 0;
        }

        lock (_gate)
        {
            var index = _items.FindIndex(t => t.Id == id);
            if (index < 0)
            {
                return 0;
            }

            entity.Id = id;
            _items[index] = entity;

            return 1;
        }
    }

    /// <summary>按 id 移除；不存在返回 0。</summary>
    public int Delete(object key)
    {
        if (key is not long id)
        {
            return 0;
        }

        lock (_gate)
        {
            return _items.RemoveAll(t => t.Id == id);
        }
    }

    /// <summary>当前条数</summary>
    public long Count()
    {
        lock (_gate)
        {
            return _items.Count;
        }
    }

    /// <summary>
    /// 移除指定订单的全部工单。
    /// </summary>
    /// <remarks>
    /// 订单被删（清空订单 / 作废删除）时调用：留着只会在队列里指向一张不存在的单。
    /// </remarks>
    public int RemoveByOrder(long orderId)
    {
        lock (_gate)
        {
            return _items.RemoveAll(t => t.OrderId == orderId);
        }
    }

    /// <summary>清空（测试与"清空订单"用）</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}

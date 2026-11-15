using YuPos.Data.Files;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;

namespace YuPos.Application.Tables;

/// <summary>桌台图上的一个桌位。</summary>
/// <param name="Table">桌台</param>
/// <param name="PendingOrderId">有未结账单时是那张单的 id；空闲为 null</param>
/// <param name="GuestCount">有客时的就餐人数（取自挂单）</param>
/// <param name="OpenedAt">开台时间</param>
public sealed record TableSlot(DiningTable Table, long? PendingOrderId, long GuestCount, string? OpenedAt)
{
    /// <summary>是否有人（有未结账单即视为占用）</summary>
    public bool IsOccupied => PendingOrderId is not null;
}

/// <summary>一个区域的桌台。</summary>
public sealed record TableAreaGroup(string Area, IReadOnlyList<TableSlot> Slots);

/// <summary>
/// 桌台服务：桌台图的数据来源与桌台管理的写入口。
///
/// <para>
/// <b>桌台存在哪</b>：配置文件（<c>app-config.json</c>），由 <see cref="AppConfigStore"/> 在内存里持有。
/// 桌台是"开业配好就很少动"的东西，跟菜品价格一样不该逼店主开数据库工具去改；
/// 而且订单里存的是<b>桌名快照</b>（<c>order.table_no</c>），本来就不依赖桌台表。
/// </para>
///
/// <para>
/// <b>"有人/空闲"怎么判断</b>：以<b>是否存在未结账单</b>为准，
/// 而不是加一个"桌台状态"字段。理由是两者必须永远一致 ——
/// 存字段就会出现"桌台显示空闲但账还挂着"（客人走了没收钱）
/// 或者"显示有人但没有单"（实际能开台）。用挂单推导则不可能不一致。
/// </para>
/// </summary>
public sealed class TableService
{
    private readonly Repositories _repos;
    private readonly AppConfigStore _config;

    public TableService(Repositories repositories, AppConfigStore config)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>配置文件路径（界面上要显示出来）</summary>
    public string ConfigPath => _config.Path;

    /// <summary>重新从磁盘读配置（记事本改完用）</summary>
    public void Reload() => _config.ReloadFromDisk();

    /// <summary>全部启用的桌台，按区域分组（大厅在前，房间次之，其余按名）</summary>
    public IReadOnlyList<TableAreaGroup> Map()
    {
        var tables = _config.Tables
            .Where(t => t.IsEnabled)
            .OrderBy(t => t.SortNo)
            .ThenBy(t => t.Id)
            .ToArray();

        // 用"未结账单"推导占用状态
        var pendingByTable = _repos.Orders.ListPending()
            .Where(o => !string.IsNullOrEmpty(o.TableNo))
            .GroupBy(o => o.TableNo!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                // 同一桌有多张挂单时取最早那张（正常不会发生，但数据层面允许）
                g => g.OrderBy(o => o.Id).First(),
                StringComparer.Ordinal);

        return tables
            .GroupBy(t => t.Area, StringComparer.Ordinal)
            .OrderBy(g => AreaOrder(g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new TableAreaGroup(
                g.Key,
                g.Select(t => pendingByTable.TryGetValue(t.Name, out var order)
                        ? new TableSlot(ToEntity(t), order.Id, order.PeopleCount, order.CreatedAt)
                        : new TableSlot(ToEntity(t), null, 0, null))
                    .ToArray()))
            .ToArray();
    }

    /// <summary>已有桌台的区域（桌台管理页用来分区展示）</summary>
    public IReadOnlyList<string> Areas() =>
        [.. _config.Tables
            .Select(t => t.Area)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(AreaOrder)
            .ThenBy(a => a, StringComparer.Ordinal)];

    /// <summary>某区域下的桌台（含停用的，管理页要能看到并重新启用）</summary>
    public IReadOnlyList<DiningTable> InArea(string area) =>
        [.. _config.Tables
            .Where(t => string.Equals(t.Area, area, StringComparison.Ordinal))
            .OrderBy(t => t.SortNo)
            .ThenBy(t => t.Id)
            .Select(ToEntity)];

    /// <summary>
    /// 新增桌台。
    /// </summary>
    /// <param name="name">桌名（唯一，同时会成为订单的桌号）</param>
    /// <param name="area">区域</param>
    public DiningTable Add(string name, string area)
    {
        var trimmedName = (name ?? string.Empty).Trim();
        if (trimmedName.Length == 0)
        {
            throw new DomainValidationException("桌名不能为空");
        }

        if (trimmedName.Length > 20)
        {
            throw new DomainValidationException("桌名过长（最多 20 个字）");
        }

        var trimmedArea = string.IsNullOrWhiteSpace(area) ? TableArea.Hall : area.Trim();

        var row = new TableRow(
            _config.NextTableId(),
            trimmedName,
            trimmedArea,
            NextSortNo(_config.Tables
                .Where(t => string.Equals(t.Area, trimmedArea, StringComparison.Ordinal))
                .Select(t => t.SortNo)),
            true);

        _config.Mutate(document =>
        {
            if (document.Tables.Any(t => string.Equals(t.Name, trimmedName, StringComparison.Ordinal)))
            {
                throw new DomainValidationException($"已经有叫「{trimmedName}」的桌台了");
            }

            return document with { Tables = [.. document.Tables, row] };
        });

        return ToEntity(row);
    }

    /// <summary>
    /// 删除桌台。
    /// </summary>
    /// <remarks>
    /// <b>有挂单时拒绝删除</b>：正在吃饭的桌被删掉，那桌的账就再也对不上了。
    /// 需要"暂时不显示"应当用停用（<see cref="SetEnabled"/>），
    /// 这样桌台图上看不到它，但不影响已经在吃的单。
    /// </remarks>
    public void Remove(long tableId)
    {
        var table = _config.Tables.FirstOrDefault(t => t.Id == tableId)
            ?? throw new DomainNotFoundException("桌台不存在");

        if (_repos.Orders.ListPending().Any(o => string.Equals(o.TableNo, table.Name, StringComparison.Ordinal)))
        {
            throw new DomainStateException($"「{table.Name}」还有未结账的单，不能删除；可以改成停用");
        }

        _config.Mutate(document => document with
        {
            Tables = [.. document.Tables.Where(t => t.Id != tableId)]
        });
    }

    /// <summary>启用 / 停用（停用后不出现在桌台图上，也不影响已有单据）</summary>
    public void SetEnabled(long tableId, bool enabled) =>
        _config.Mutate(document =>
        {
            var table = document.Tables.FirstOrDefault(t => t.Id == tableId)
                ?? throw new DomainNotFoundException("桌台不存在");

            return document with
            {
                Tables =
                [
                    .. document.Tables.Select(t => t.Id == table.Id ? t with { IsEnabled = enabled } : t)
                ]
            };
        });

    /// <summary>找某桌当前的挂单（点桌台图时用）</summary>
    public Order? PendingOrderOf(string tableName) =>
        _repos.Orders.ListPending()
            .Where(o => string.Equals(o.TableNo, tableName, StringComparison.Ordinal))
            .OrderBy(o => o.Id)
            .FirstOrDefault();

    /// <summary>区域内排序：内置区域（大厅、房间）在前，其余按名字</summary>
    private static int AreaOrder(string area)
    {
        var index = TableArea.BuiltIn.ToList().FindIndex(a => string.Equals(a, area, StringComparison.Ordinal));
        return index >= 0 ? index : TableArea.BuiltIn.Count;
    }

    /// <summary>未使用的桌台名提示（新增时给默认值用）</summary>
    public string SuggestName(string area)
    {
        var used = InArea(area).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        if (string.Equals(area, TableArea.Room, StringComparison.Ordinal))
        {
            for (var i = 1; i < 100; i++)
            {
                var candidate = $"包间{i}";
                if (!used.Contains(candidate))
                {
                    return candidate;
                }
            }

            return "包间";
        }

        for (var i = 1; i < 200; i++)
        {
            var candidate = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }

    private static DiningTable ToEntity(TableRow row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        Area = row.Area,
        SortNo = row.SortNo,
        IsEnabled = row.IsEnabled,
        CreatedAt = string.Empty
    };

    private static long NextSortNo(IEnumerable<long> existing)
    {
        var max = existing.Select(v => (long?)v).Max() ?? 0;
        return max + 1;
    }
}

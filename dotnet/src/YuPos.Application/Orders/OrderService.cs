using Microsoft.Data.Sqlite;
using YuPos.Data.Repositories;
using YuPos.Domain;
using YuPos.Domain.Entities;
using YuPos.Domain.Orders;
using YuPos.Domain.Payments;
using YuPos.Domain.Runtime;

namespace YuPos.Application.Orders;

/// <summary>订单详情：订单头 + 算好有效数量的明细。</summary>
public sealed record OrderDetail(Order Order, OrderLineSet Lines);

/// <summary>清空订单的结果。</summary>
/// <param name="Deleted">删掉的张数</param>
/// <param name="Kept">剩下的张数（默认只删未结账/已作废的，已收款单会留着）</param>
public sealed record PurgeOrdersResult(int Deleted, int Kept);

/// <summary>出单结果。</summary>
/// <param name="Plan">本次要出的内容（首单 / 加菜 / 退菜）</param>
/// <param name="MarkedRowIds">已被标记为"已派发"的明细行 id</param>
public sealed record KitchenDispatchResult(KitchenTicketPlan Plan, IReadOnlyList<long> MarkedRowIds)
{
    public bool HasAnything => !Plan.IsEmpty;
}

/// <summary>
/// 订单编排：把领域规则、仓储、打印串成一条完整的业务动作。
///
/// <para>
/// <b>为什么单独一层</b>：旧版把这些写在 IPC 处理函数里 ——
/// 界面上点一下就走一遍，脚本或其它入口想复用就得复制粘贴，
/// 于是"退菜要不要重算总额"这种规则就会有两份实现，迟早不一致。
/// 收到这一层之后，界面只负责收集输入与展示结果。
/// </para>
///
/// <para>
/// <b>每个改动都在一个事务里</b>：明细与订单总额必须一起成功或一起失败。
/// 中途断电只写了明细、没更新总额，就会出现"明细加起来 100、订单总额 80"，
/// 这种账最难查（表面上都能读，就是不对）。
/// </para>
///
/// <para>
/// <b>时间是注入的</b>：测试传固定时间，不依赖"今天是几号" ——
/// 否则跨日跑测试会得到不同结果（单号流水按营业日分组，跨日就是新的一天）。
/// </para>
/// </summary>
public sealed class OrderService
{
    private readonly Repositories _repos;
    private readonly SqliteConnection _connection;
    private readonly Func<DateTime> _now;

    private readonly Func<int> _cutHour;

    public OrderService(
        Repositories repositories,
        Func<DateTime>? now = null,
        Func<int>? bizDayCutHour = null)
    {
        _repos = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _connection = repositories.Connection;
        _now = now ?? (() => AppTime.Now);

        // **用委托而不是 int 快照**：切点是设置项，改了之后要立刻生效，
        // 不能让"开机时读到的值"决定这一天的单号与汇总
        _cutHour = bizDayCutHour ?? (() => BizCalendar.DefaultCutHour);
    }

    // ─────────────────────────── 开单 ───────────────────────────

    /// <summary>
    /// 用购物车开一张待支付单。
    /// </summary>
    /// <param name="cart">购物车（会先校验：不能为空、金额必须大于 0）</param>
    /// <param name="operatorId">经手人</param>
    /// <param name="orderNoPrefix">单号前缀（门店自定义）</param>
    public Order CreateOrder(DraftCart cart, long operatorId, string orderNoPrefix = OrderNumber.DefaultPrefix)
    {
        ArgumentNullException.ThrowIfNull(cart);
        cart.EnsureValidForCheckout();

        var now = _now();
        var createdAt = AppTime.ToDbText(now);

        using var transaction = _connection.BeginTransaction();

        var orderNo = NextOrderNo(orderNoPrefix, now);

        var order = new Order
        {
            OrderNo = orderNo,
            TableNo = cart.TableNo,
            PeopleCount = cart.PeopleCount,
            TotalCent = cart.TotalCent,
            PaidCent = 0,
            Status = OrderStatus.Pending,
            OperatorId = operatorId,
            Remark = cart.Remark,
            CreatedAt = createdAt
        };

        var orderId = _repos.Orders.Insert(order);
        order.Id = orderId;

        foreach (var row in cart.ToOrderItems())
        {
            row.OrderId = orderId;
            row.CreatedAt = createdAt;
            row.ChangedBy = operatorId;
            _repos.OrderItems.Insert(row);
        }

        transaction.Commit();
        return order;
    }

    /// <summary>
    /// 生成当天的下一个单号。
    /// </summary>
    /// <remarks>
    /// 流水号按**营业日**分组存在 <c>order_seq</c> 表里，与旧版一致。
    /// 不用"查当天最大单号 +1"：并发或补录时会撞号，
    /// 而单号是顾客与账目的唯一凭据，不能重复。
    /// </remarks>
    private string NextOrderNo(string prefix, DateTime now)
    {
        var cutHour = CutHour;

        var bizDate = BizCalendar.ToBizDate(now, cutHour);
        var existing = _repos.OrderSeqs.GetByKey(bizDate);
        var next = (existing?.Seq ?? 0) + 1;

        var row = new OrderSeq { BizDate = bizDate, Seq = next };
        if (existing is null)
        {
            _repos.OrderSeqs.Insert(row);
        }
        else
        {
            _repos.OrderSeqs.Update(row, bizDate);
        }

        // 单号里的日期也是营业日：凌晨 1 点开的单跟"当天晚饭那批"同一个日期段，
        // 否则同一个营业日的单号会出现两种日期前缀
        return OrderNumber.Build(BizCalendar.ToCompactDate(now, cutHour), (int)next, prefix);
    }

    /// <summary>营业日切点（凌晨几点算前一天），来自设置</summary>
    private int CutHour => BizCalendar.NormalizeCutHour(_cutHour());

    // ─────────────────────────── 查询 ───────────────────────────

    /// <summary>取订单详情（明细已算好有效数量）</summary>
    public OrderDetail? GetDetail(long orderId)
    {
        var order = _repos.Orders.GetByKey(orderId);
        if (order is null)
        {
            return null;
        }

        return new OrderDetail(order, OrderLineCalculator.Decorate(_repos.OrderItems.ListByOrder(orderId)));
    }

    /// <summary>取订单详情；不存在则抛异常（写操作用它，避免空引用）</summary>
    private OrderDetail RequireDetail(long orderId) =>
        GetDetail(orderId) ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

    /// <summary>当前未结账的挂单（按桌号筛选用）</summary>
    public IReadOnlyList<Order> ListPending(string? tableNo = null) => _repos.Orders.ListPending(tableNo);

    // ─────────────────────────── 查询（订单管理页） ───────────────────────────

    /// <summary>
    /// 按条件分页查询订单，并给出**整个筛选范围**的汇总。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 汇总必须是全范围的，不是当前页的：翻到第 2 页金额就变了，
    /// 对账时会被误导 —— 这一条是 <see cref="OrderRepository.Totals"/> 的设计前提。
    /// </para>
    /// <para>
    /// 页码从 1 开始（界面上也显示"第 1 页"）；超出范围时<b>夹到最后一页</b>而不是返回空，
    /// 这样"查到最后一页、删掉几条再点下一页"不会突然变成一片空白。
    /// </para>
    /// <para>
    /// <b>两个边界条件在这里兜，不指望每个调用方自己管</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><b>起止日期反了 → 自动对调</b>。静默返回空最坑：
    ///     人会以为"这天真的一单都没有"。对调之后总能给出他真正想看的那一段。</item>
    ///   <item><b>状态传了不认识的值 → 明确报错</b>。返回空同样会被误读成"没有单"；
    ///     而这其实是程序写错了，应该当场说出来。</item>
    /// </list>
    /// </remarks>
    public OrderQueryResult Query(OrderQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var pageSize = Math.Clamp(query.PageSize, 1, 500);

        // 起止反了就对调：让人先看到结果，比返回空、比报错都友好
        var fromDate = query.From <= query.To ? query.From : query.To;
        var toDate = query.From <= query.To ? query.To : query.From;

        // **营业日区间**：一个营业日 = [当天 05:00, 次日 04:59:59]。
        // 直接按 "yyyy-MM-dd" 拼会把凌晨那几单漏掉（它们属于前一天），
        // 于是"查昨天"查不到凌晨 1 点那一桌 —— 收银员会以为账丢了。
        var (from, _) = BizCalendar.QueryRangeText(fromDate.ToDateTime(TimeOnly.MinValue), CutHour);
        var (_, to) = BizCalendar.QueryRangeText(toDate.ToDateTime(TimeOnly.MinValue), CutHour);

        var status = NormalizeStatus(query.Status);

        var totals = _repos.Orders.Totals(from, to, status, query.Keyword);

        var pageCount = (int)Math.Max(1, (totals.OrderCount + pageSize - 1) / pageSize);
        var page = Math.Clamp(query.Page, 1, pageCount);

        var rows = _repos.Orders.List(
            from,
            to,
            status,
            query.Keyword,
            limit: pageSize,
            offset: (page - 1) * pageSize);

        return new OrderQueryResult(rows, totals, page, pageSize);
    }

    /// <summary>
    /// 把状态参数收敛成"要过滤的值"或 null（不过滤）。
    /// </summary>
    /// <remarks>
    /// 空串与 <c>ALL</c> 都表示不限（界面上"不限"就是这两种之一）。
    /// <b>其他不认识的取值直接报错</b>：静默当成空结果会让人以为"这天没有单"，
    /// 而这其实是程序把状态值写错了 —— 那种错必须当场暴露，不能装成正常。
    /// </remarks>
    private static string? NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status) ||
            string.Equals(status, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var known = status is OrderStatus.Pending
            or OrderStatus.Paid
            or OrderStatus.Making
            or OrderStatus.Done
            or OrderStatus.Cancelled;

        return known
            ? status
            : throw new DomainValidationException($"没有「{status}」这种订单状态，请检查查询条件");
    }

    // ─────────────────────────── 加菜 ───────────────────────────

    /// <summary>
    /// 给已存在的订单加菜。
    /// </summary>
    /// <remarks>
    /// 加菜记成 <c>ADD</c> 行而不是改原行的数量 ——
    /// 客人第二次点的与第一次点的是两件事，厨房要分别出单、
    /// 退菜时也要能只退掉后加的那份。这是旧版踩过坑之后定下的模型。
    /// </remarks>
    public Order AddDishes(long orderId, DraftCart additions, long operatorId)
    {
        ArgumentNullException.ThrowIfNull(additions);

        if (additions.IsEmpty)
        {
            throw new DomainValidationException("没有要加的菜");
        }

        var detail = RequireDetail(orderId);
        OrderStateMachine.EnsureEditable(detail.Order);

        var now = _now();
        var changedAt = AppTime.ToDbText(now);

        using var transaction = _connection.BeginTransaction();

        foreach (var line in additions.Lines)
        {
            _repos.OrderItems.Insert(new OrderItem
            {
                OrderId = orderId,
                DishId = line.DishId,
                DishName = line.DishName,
                // **分类 id 必须带上**：出单时按"分类 → 出品口"找机器，只存分类名的话
                // 加菜单会全部落到默认厨房机（烧烤单打进热菜口，厨师看不到那张纸）。
                CategoryId = line.Dish?.CategoryId,
                CategoryName = line.CategoryName,
                PriceCent = line.PriceCent,
                // 加菜行的 qty 与 amount 留 0：有效数量只看 change_qty，
                // 否则同一份菜会被算两次（一次通过 qty、一次通过 change_qty）
                Qty = 0,
                AmountCent = 0,
                Remark = line.Remark,
                PrintKitchen = line.PrintKitchen,
                KitchenPrinterId = line.Dish?.KitchenPrinterId,
                IsCustom = line.IsCustom,
                ChangeType = ItemChangeType.Add,
                ChangeQty = line.Qty,
                // 单位也要带过来：加菜行同样要上小票与厨房单，
                // 少了它按斤/按瓶的菜会被显示成"份"（龙虾按斤、茅台按瓶，都会印错）
                Unit = line.Unit,
                Seq = line.IsCustom ? -1 : 0,
                ChangePrinted = false,
                ChangedBy = operatorId,
                ChangedAt = changedAt,
                CreatedAt = changedAt
            });
        }

        var total = RecomputeTotals(orderId, operatorId, changedAt);
        transaction.Commit();

        return total;
    }

    // ─────────────────────────── 退菜 ───────────────────────────

    /// <summary>
    /// 退菜：写一条 <c>VOID</c> 留痕行指向被退的那行。
    /// </summary>
    /// <param name="orderId">订单</param>
    /// <param name="itemId">被退的明细行 id（可以是原始行，也可以是加菜行）</param>
    /// <param name="qty">退几份；为空表示全退</param>
    /// <param name="operatorId">经手人</param>
    public Order VoidItem(long orderId, long itemId, long? qty, long operatorId)
    {
        var detail = RequireDetail(orderId);
        OrderStateMachine.EnsureEditable(detail.Order);

        var line = ItemChangeRules.RequireLine(detail.Lines, itemId);

        // 规则层负责"能退几份 / 不能退退菜留痕"这些判断，编排层不重复实现
        var voidQty = ItemChangeRules.ValidateVoid(new VoidRequest(line, qty));

        var now = _now();
        var changedAt = AppTime.ToDbText(now);

        // **immediate 事务**：退菜是"先看剩几份、再写一条退账"，两步之间必须没有空隙。
        // 默认的 deferred 事务要到第一次写才拿锁，于是两个实例同时退同一份菜时
        // 双方都能通过校验、各写一条 VOID：合计退 4 份而菜只有 2 份，
        // 计算层用 Math.Max(0, …) 夹住 —— 第二个人的退账就静默消失了（账对得上，事实不对）。
        using var transaction = _connection.BeginTransaction(deferred: false);

        // 锁拿到之后再复核一次剩余份数：上面那次校验用的是事务外读到的快照
        EnsureStillVoidable(orderId, itemId, voidQty, transaction);

        _repos.OrderItems.Insert(new OrderItem
        {
            OrderId = orderId,
            DishId = line.Item.DishId,
            DishName = line.DishName,
            // 退菜行继承原行的分类：退菜单同样要进对的出品口
            CategoryId = line.Item.CategoryId,
            CategoryName = line.CategoryName,
            PriceCent = line.PriceCent,
            Qty = 0,
            AmountCent = 0,
            Remark = line.Remark,
            // 退菜也要通知厨房（停做），所以沿用原行的厨房标记
            PrintKitchen = line.PrintKitchen,
            KitchenPrinterId = line.KitchenPrinterId,
            IsCustom = line.IsCustom,
            ChangeType = ItemChangeType.Void,
            ChangeQty = voidQty,
            RefItemId = itemId,
            // 退菜单上也要写清单位（"退 1 斤"和"退 1 份"对厨房是两件事）
            Unit = line.Unit,
            Seq = 0,
            ChangePrinted = false,
            ChangedBy = operatorId,
            ChangedAt = changedAt,
            CreatedAt = changedAt
        });

        var total = RecomputeTotals(orderId, operatorId, changedAt);
        transaction.Commit();

        return total;
    }

    /// <summary>
    /// 事务内复核：这份菜现在还剩几份可退。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么还要查一遍</b>：<see cref="VoidItem"/> 开头那次校验读的是事务外的快照。
    /// 两个实例同时退同一份菜（旧版单实例互斥名没有 <c>Global\</c>，
    /// 快速用户切换或远程桌面就能开两个）时，双方都通过校验、各写一条 VOID ——
    /// 合计退 4 份而菜只有 2 份，计算层的 <c>Math.Max(0, …)</c> 把差额夹成 0，
    /// 第二个人那次退账就静默消失了：账对得上，事实不对。
    /// </para>
    /// <para>
    /// 配合 <c>BeginTransaction(deferred: false)</c>（BEGIN IMMEDIATE）才真正有效：
    /// 拿到写锁之后再读，读到的一定是最新已提交的状态。
    /// </para>
    /// </remarks>
    private void EnsureStillVoidable(
        long orderId,
        long itemId,
        long voidQty,
        SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT
                -- 加菜行的 qty 故意留 0（有效数量只看 change_qty），所以基数要分情况取
                CASE WHEN i.change_type = 'ADD' THEN i.change_qty ELSE i.qty END AS base,
                IFNULL((SELECT SUM(v.change_qty) FROM order_item v
                         WHERE v.ref_item_id = i.id AND v.change_type = 'VOID'), 0) AS voided
              FROM order_item i
             WHERE i.id = $id AND i.order_id = $orderId
             LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", itemId);
        command.Parameters.AddWithValue("$orderId", orderId);

        using var reader = command.ExecuteReader();

        if (!reader.Read())
        {
            throw new DomainNotFoundException("这行菜已经不在单里了（另一个人刚刚改过这张单？）");
        }

        var remaining = Math.Max(0, reader.GetInt64(0) - reader.GetInt64(1));

        if (remaining < voidQty)
        {
            throw new DomainStateException(
                remaining <= 0
                    ? "这份菜刚刚已经被全部退掉了，请刷新后重试"
                    : $"这份菜现在只剩 {remaining} 份可退（你点了 {voidQty} 份），请刷新后重试");
        }
    }

    /// <summary>
    /// 撤销一次退菜（客人又反悔说"这道还是要"）。
    /// </summary>
    /// <remarks>
    /// 直接删掉那条退菜留痕行，而不是再记一条"反撤销" ——
    /// 留痕是为了让厨房知道"退了"，撤销等于那次通知从未发生。
    /// 再记一条会让明细越滚越长且语义含混。
    /// </remarks>
    public Order UndoVoid(long orderId, long voidRowId, long operatorId)
    {
        var detail = RequireDetail(orderId);
        OrderStateMachine.EnsureEditable(detail.Order);

        var voidRow = ItemChangeRules.RequireVoidRow(detail.Lines, voidRowId);
        var now = _now();
        var changedAt = AppTime.ToDbText(now);

        using var transaction = _connection.BeginTransaction();

        _repos.OrderItems.Delete(voidRow.Id);
        var total = RecomputeTotals(orderId, operatorId, changedAt);
        transaction.Commit();

        return total;
    }

    // ─────────────────────────── 出单 ───────────────────────────

    /// <summary>
    /// 规划本次要送厨房的内容（不改数据）。
    /// </summary>
    /// <remarks>
    /// 只返回计划，不动 <c>printed_qty</c>。真正标记放在
    /// <see cref="MarkKitchenDispatched"/> 里 ——
    /// 因为"已派发"要**先投递再标记**：先标记后投递的话，
    /// 打印机卡纸就会永久丢掉这张单（标记说已出、实际没出）。
    /// </remarks>
    public KitchenTicketPlan PlanKitchen(long orderId) =>
        KitchenTicketPlanner.Plan(RequireDetail(orderId).Lines);

    /// <summary>
    /// 标记这些明细行已派发到厨房。
    /// </summary>
    /// <remarks>
    /// <b>无论打印成功与否都要标记</b>（与旧版一致）：
    /// 打印机没纸时若不算已派发，收银员每点一次"出单"都会重打一遍，
    /// 厨房会收到好几张同样的单。宁可漏一张让人工补，
    /// 也不要重复轰炸厨房 —— 这个取舍是刻意的。
    /// </remarks>
    public int MarkKitchenDispatched(long orderId, IReadOnlyList<long> rowIds, long? ticketId = null)
    {
        ArgumentNullException.ThrowIfNull(rowIds);

        if (rowIds.Count == 0)
        {
            return 0;
        }

        var detail = RequireDetail(orderId);

        using var transaction = _connection.BeginTransaction();

        var affected = 0;
        foreach (var line in detail.Lines.Lines.Where(l => rowIds.Contains(l.Id)))
        {
            var item = line.Item;

            if (item.ChangeType == ItemChangeType.Void)
            {
                // 退菜行标记"已通知厨房停做"
                item.ChangePrinted = true;
                item.PrintedTicketId = ticketId;
            }
            else
            {
                // 原始行与加菜行记已派发份数
                item.PrintedQty = item.ChangeType == ItemChangeType.Add
                    ? item.ChangeQty
                    : Math.Max(item.PrintedQty, line.EffectiveQty + line.VoidedQty);
                item.PrintedTicketId = ticketId;
                item.ChangePrinted = true;
            }

            _repos.OrderItems.Update(item, item.Id);
            affected++;
        }

        transaction.Commit();
        return affected;
    }

    // ─────────────────────────── 结算 / 作废 ───────────────────────────

    /// <summary>
    /// 现金结算。
    /// </summary>
    /// <param name="orderId">订单</param>
    /// <param name="operatorId">收款人</param>
    /// <param name="paidCent">
    /// 实收金额；留空为按应收金额收。填了较小的数就是**给了优惠**。
    /// </param>
    /// <remarks>
    /// 只处理现金；微信付款码走收款编排（P6），成功后调用
    /// <see cref="MarkPaid"/>，这条路径是共用的。
    /// </remarks>
    public Order CheckoutCash(long orderId, long operatorId, long? paidCent = null)
    {
        var detail = RequireDetail(orderId);

        if (detail.Order.TotalCent <= 0)
        {
            throw new DomainValidationException("订单金额为 0，无法结算");
        }

        // 优惠：实收可以少于应收（差额就是让价），但不能为 0 或负数，也不能多于应收。
        //
        // **多收的不是优惠，是找零**：顾客给 100 收 88 的单，实收该记 88
        // （多出来的 12 会找回去）。把 100 记成实收会把营业额抬高，对账时怎么都对不上 ——
        // 所以这里直接拦住并说清楚该填多少。
        var paid = paidCent ?? detail.Order.TotalCent;

        if (paid <= 0)
        {
            throw new DomainValidationException("实收金额必须大于 0");
        }

        if (paid > detail.Order.TotalCent)
        {
            throw new DomainValidationException(
                $"实收 {Money.ToYuanWithSymbol(paid)} 大于应收 {Money.ToYuanWithSymbol(detail.Order.TotalCent)}；"
                + "多出来的是找零，实收请填应收金额");
        }

        var now = _now();
        var paidAt = AppTime.ToDbText(now);

        using var transaction = _connection.BeginTransaction();

        var order = MarkPaid(orderId, PaymentMethod.Cash, paid, operatorId, paidAt);

        // pay_no 是 NOT NULL + UNIQUE 的本地支付流水号。
        // 早先漏写它 → 第二次收款就撞唯一约束（SQLite Error 19），
        // 而且报错发生在收款路径上，属于"钱已收、流水写不进"的严重问题。
        // 这个缺陷是单元测试抓出来的。
        var payNo = NextPayNo();

        _repos.PayTransactions.Insert(new PayTransaction
        {
            OrderId = orderId,
            PayNo = payNo,
            Method = PaymentMethod.Cash,
            // 流水记**实收**：这才是真正进抽屉的钱，汇总与对账都靠它
            AmountCent = paid,
            Status = PayStatus.Success,
            OperatorId = operatorId,
            ConfirmedBy = operatorId,
            CreatedAt = paidAt,
            FinishedAt = paidAt
        });

        transaction.Commit();
        return order;
    }

    /// <summary>
    /// 分配一个还没用过的本地支付流水号。
    /// </summary>
    /// <remarks>
    /// 收款要在**调微信之前**先把"意图"落到 <c>pay_transaction</c>（状态 WAITING），
    /// 所以流水号得先要到手 —— 那条意图行就是断电后唯一能救人的线索。
    /// </remarks>
    public string NextPayNo() => PayNumbers.Next(_now(), candidate => PayNoExists(candidate), CutHour);
    /// <summary>
    /// 微信付款码收款**已确认收到钱**之后结账。
    /// </summary>
    /// <param name="orderId">订单</param>
    /// <param name="wxTransactionId">微信支付订单号（成功时微信返回，对账要用）</param>
    /// <param name="operatorId">收款人</param>
    /// <param name="payNo">
    /// 调微信之前就写下的那条"收款意图"的流水号。传了它就把那一行**改成成功**，
    /// 而不是再插一行 —— 否则一次收款会留下两条流水，对账永远对不上。
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>只有确认收到钱才允许调用它</b>（见 <c>PaymentService</c>：
    /// 下单/查单判定为成功之后才走到这里）。"不确定"一律不得结账 ——
    /// 那等于白送一份菜。
    /// </para>
    /// <para>
    /// 金额固定按**应收**记：付款码支付的金额由下单时的 <c>total_fee</c> 决定，
    /// 顾客实际付的就是这个数（优惠要在下单之前用实收金额算好）。
    /// </para>
    /// </remarks>
    public Order CheckoutWechat(long orderId, string? wxTransactionId, long operatorId, string? payNo = null)
    {
        var detail = RequireDetail(orderId);

        if (detail.Order.TotalCent <= 0)
        {
            throw new DomainValidationException("订单金额为 0，无法结算");
        }

        // 写前意图存在就改成成功，不存在（老路径/测试直接调）才新插一行
        var intent = payNo is null ? null : _repos.PayTransactions.GetByPayNo(payNo);

        // **实收必须是"当初提交给微信的那个金额"，不是"现在的应收"**。
        // 收款要查单轮询几十秒，这期间完全可能有人退菜/加菜：
        // 拿当前应收落账就成了"微信扣 100、账上记 80"（或反过来），
        // 而事后两套自校验比的都是这两个被改过的数 —— 查不出来。
        // 这里直接拒绝，交给上层转成"已收款未记账，请人工核对"，不许程序猜。
        var chargedCent = intent?.AmountCent ?? detail.Order.TotalCent;

        if (chargedCent != detail.Order.TotalCent)
        {
            throw new DomainStateException(
                $"微信实扣 {Money.ToYuanWithSymbol(chargedCent)} 与当前应收 "
                + $"{Money.ToYuanWithSymbol(detail.Order.TotalCent)} 不一致（收款过程中订单被改过）。"
                + "按实扣金额记账还是退差额，需要人工确认");
        }

        var now = _now();
        var paidAt = AppTime.ToDbText(now);

        using var transaction = _connection.BeginTransaction();

        var order = MarkPaid(orderId, PaymentMethod.WxMicropay, chargedCent, operatorId, paidAt);

        if (intent is null)
        {
            _repos.PayTransactions.Insert(new PayTransaction
            {
                OrderId = orderId,
                PayNo = payNo ?? NextPayNo(),
                Method = PaymentMethod.WxMicropay,
                TransactionId = wxTransactionId,
                OutTradeNo = order.OrderNo,
                TradeType = "MICROPAY",
                TradeState = WxTradeState.Success,
                AmountCent = chargedCent,
                Status = PayStatus.Success,
                OperatorId = operatorId,
                ConfirmedBy = operatorId,
                CreatedAt = paidAt,
                FinishedAt = paidAt
            });
        }
        else
        {
            intent.Status = PayStatus.Success;
            intent.TransactionId = wxTransactionId;
            intent.OutTradeNo = order.OrderNo;
            intent.TradeType = "MICROPAY";
            intent.TradeState = WxTradeState.Success;
            // **不动 intent.AmountCent**：那是提交给微信的实扣金额，是唯一的对账锚点
            intent.OperatorId = operatorId;
            intent.ConfirmedBy = operatorId;
            intent.ErrCode = null;
            intent.ErrCodeDes = null;
            intent.FinishedAt = paidAt;
            intent.UpdatedAt = paidAt;

            _repos.PayTransactions.Update(intent, intent.Id);
        }

        transaction.Commit();
        return order;
    }

    /// <summary>
    /// 流水号是否已存在（**点查，不读全表**）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 原先用 <c>_repos.PayTransactions.All().Any(...)</c> 查重：把整张流水表读进内存再逐条比较。
    /// 28 行时无感，但一年 11 万行后，<b>每次收款</b>都要分配 11 万个对象 + GC，
    /// 收银台会偶发卡顿 —— 这是"每天大量订单"最先崩的地方。
    /// </para>
    /// <para>
    /// <c>pay_no</c> 有 <c>UNIQUE</c> 约束（SQLite 自动建索引），所以改成点查是 O(log n)。
    /// </para>
    /// </remarks>
    private bool PayNoExists(string payNo)
    {
        using var command = _repos.Connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM pay_transaction WHERE pay_no = $no LIMIT 1;";
        command.Parameters.AddWithValue("$no", payNo);

        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// 把订单标记为已支付（现金与微信共用）。
    /// </summary>
    private Order MarkPaid(long orderId, string payMethod, long amountCent, long operatorId, string paidAt)
    {
        var order = _repos.Orders.GetByKey(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        // **必须先显式判断"订单还是待支付"**，不能只靠 EnsureCanTransition：
        // 状态机为了支持幂等保存，把"同状态迁移"视为合法，
        // 于是 PAID → PAID 会被放行 —— 结果是**已支付的订单能再收一次款**，
        // 多写一条支付流水。这是资金安全问题，单元测试抓出来的。
        // "能不能收款"是业务前置条件，不是通用的状态迁移。
        if (!string.Equals(order.Status, OrderStatus.Pending, StringComparison.Ordinal))
        {
            throw new DomainStateException(
                $"订单当前是「{OrderStateMachine.TextOf(order.Status)}」，不能再次收款");
        }

        OrderStateMachine.EnsureCanTransition(order.Status, OrderStatus.Paid);

        order.Status = OrderStatus.Paid;
        order.PayMethod = payMethod;
        order.PaidCent = amountCent;

        // 让价 = 应收 - 实收。**由收款路径算好落库**，读的地方不再猜 ——
        // 以后有别的减项（抹零、赠菜）时，这个数不会跟着含义漂移
        order.DiscountCent = Math.Max(0, order.TotalCent - amountCent);

        order.PaidAt = paidAt;
        order.ConfirmedBy = operatorId;
        order.UpdatedAt = paidAt;

        _repos.Orders.Update(order, orderId);
        return order;
    }

    /// <summary>作废订单（必须填原因）</summary>
    public Order Cancel(long orderId, string reason, long operatorId)
    {
        var detail = RequireDetail(orderId);
        var validReason = ItemChangeRules.ValidateCancelReason(reason);

        // 同样的道理：状态机允许"同状态迁移"，所以必须显式拦住重复作废 ——
        // 否则第二次作废会把第一次的原因覆盖掉，事后查不清是谁为什么撤的单。
        if (OrderStateMachine.IsTerminal(detail.Order.Status))
        {
            throw new DomainStateException(
                $"订单已是「{OrderStateMachine.TextOf(detail.Order.Status)}」，不能重复作废");
        }

        OrderStateMachine.EnsureCanTransition(detail.Order.Status, OrderStatus.Cancelled);

        var order = detail.Order;
        var now = AppTime.ToDbText(_now());

        order.Status = OrderStatus.Cancelled;
        order.CancelReason = validReason;
        order.CancelledAt = now;
        order.ConfirmedBy = operatorId;
        order.UpdatedAt = now;

        _repos.Orders.Update(order, orderId);
        return order;
    }

    // ─────────────────────────── 清库（开发/测试用） ───────────────────────────

    /// <summary>
    /// 删除一张订单及其全部关联记录。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这是给开发与测试用的</b>：正式营业时删掉已收款的单，账目就再也对不上了。
    /// 界面上调用它必须经过明确确认（说清"会删掉什么"），不要做成顺手可点的按钮。
    /// </para>
    /// <para>
    /// <b>删除顺序不能随便</b>：外键没有级联的表必须先删，
    /// 而且 <c>order_item.ref_item_id</c> 是自引用（退菜行指向被退的行），
    /// 直接删父行会撞外键 —— 所以先把自引用断开再删。
    /// </para>
    /// </remarks>
    public bool DeleteOrder(long orderId)
    {
        using var transaction = _connection.BeginTransaction();

        var deleted = DeleteOrdersCore(orderId, transaction);

        transaction.Commit();
        return deleted > 0;
    }

    /// <summary>
    /// 清空订单（开发/测试用）。
    /// </summary>
    /// <param name="includeSettled">
    /// 是否连**已结账**的单一起删。默认 <c>false</c> —— 只删未结账/已作废的。
    /// </param>
    /// <param name="resetNumbering">
    /// 是否把单号流水也归零。默认 <c>false</c>。
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>默认值为什么翻过来</b>：原来默认"全删 + 单号归零"，而入口只是自检面板上一个
    /// 与「打开输出目录」上下相邻的按钮。点错一次就会把 <c>pay_transaction</c> /
    /// <c>pay_log</c> 里**已收款的流水**一起删掉，再把单号归零 ——
    /// 单号同时是微信的 <c>out_trade_no</c>，复用历史单号会让对账彻底失去锚点。
    /// </para>
    /// <para>
    /// 现在：只删"未结账/已作废"的单（这类单没有成功流水，删了不破坏账目），
    /// 已结账/制作中/已完成的一律保留并回报数量。真要全删得显式传参。
    /// </para>
    /// </remarks>
    public PurgeOrdersResult DeleteAllOrders(bool includeSettled = false, bool resetNumbering = false)
    {
        using var transaction = _connection.BeginTransaction();

        var deleted = DeleteOrdersCore(null, transaction, unsettledOnly: !includeSettled);

        // 单号归零只在"真的清空了"时才有意义：还有已结账单留着时归零，
        // 新旧单号会撞在一起（那是账目，不是测试数据）
        if (resetNumbering && includeSettled)
        {
            Execute(transaction, "DELETE FROM order_seq;");
        }

        transaction.Commit();

        var kept = _repos.Orders.Count();
        return new PurgeOrdersResult(deleted, (int)kept);
    }

    /// <summary>
    /// 真正的删除动作。
    /// </summary>
    /// <param name="orderId">只删这一张；null 表示删全部</param>
    /// <param name="transaction">调用方的事务（保证整批一起成功或一起失败）</param>
    /// <param name="unsettledOnly">只删"未结账/已作废"的单（保留已收款账目）</param>
    private int DeleteOrdersCore(long? orderId, SqliteTransaction transaction, bool unsettledOnly = false)
    {
        var child = ChildPredicate(orderId, unsettledOnly);
        var own = OwnPredicate(orderId, unsettledOnly);

        // ① 断开明细的自引用：退菜行指向"被退的那一行"，
        //    不断开就先删父行会被外键拦住
        Execute(
            transaction,
            $"UPDATE order_item SET ref_item_id = NULL WHERE ref_item_id IS NOT NULL{child};",
            orderId);

        // ② 微信报文留痕挂在流水上，先删它
        Execute(
            transaction,
            $"DELETE FROM pay_log WHERE transaction_id IN (SELECT id FROM pay_transaction WHERE 1 = 1{child});",
            orderId);

        // ③ 没有级联的表：支付流水、打印日志、厨房工单
        Execute(transaction, $"DELETE FROM pay_transaction WHERE 1 = 1{child};", orderId);
        Execute(transaction, $"DELETE FROM print_log WHERE 1 = 1{child};", orderId);
        Execute(transaction, $"DELETE FROM print_ticket WHERE 1 = 1{child};", orderId);

        // ④ 明细（order_item.order_id 有 CASCADE，但显式删更清楚，也便于计数）
        Execute(transaction, $"DELETE FROM order_item WHERE 1 = 1{child};", orderId);

        // ⑤ 最后删订单本身。
        //    **注意列名不同**：其它表的外键列叫 order_id，
        //    而 "order" 自己的主键叫 id —— 复用 $child 会得到
        //    "no such column: order_id"（已踩过一次）。
        return Execute(transaction, $"DELETE FROM \"order\" WHERE 1 = 1{own};", orderId);
    }

    /// <summary>只删"未结账/已作废"时，用来圈定范围的状态集合</summary>
    private const string UnsettledStatuses = "status IN ('PENDING', 'CANCELLED')";

    /// <summary>子表（按 order_id 关联）的附加条件</summary>
    private static string ChildPredicate(long? orderId, bool unsettledOnly) =>
        orderId is not null
            ? " AND order_id = $id"
            : unsettledOnly
                ? $" AND order_id IN (SELECT id FROM \"order\" WHERE {UnsettledStatuses})"
                : string.Empty;

    /// <summary>订单表自己的附加条件（主键叫 id）</summary>
    private static string OwnPredicate(long? orderId, bool unsettledOnly) =>
        orderId is not null
            ? " AND id = $id"
            : unsettledOnly
                ? $" AND {UnsettledStatuses}"
                : string.Empty;


    private int Execute(SqliteTransaction transaction, string sql, long? orderId = null)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        if (orderId is { } id)
        {
            command.Parameters.AddWithValue("$id", id);
        }

        return command.ExecuteNonQuery();
    }

    // ─────────────────────────── 内部 ───────────────────────────

    /// <summary>
    /// 按当前明细重算订单总额并写回。
    /// </summary>
    /// <remarks>
    /// 每次改单都**整单重算**，而不是"在旧总额上加减" ——
    /// 增量更新一旦有一次算错，误差会一直累积且无人发现；
    /// 整单重算的代价只是多读一次明细，换来的是随时可以从明细复原总额。
    /// </remarks>
    private Order RecomputeTotals(long orderId, long operatorId, string updatedAt)
    {
        var rows = _repos.OrderItems.ListByOrder(orderId);
        var set = OrderLineCalculator.Decorate(rows);
        var total = set.Effective.Sum(l => l.EffectiveAmountCent);

        var order = _repos.Orders.GetByKey(orderId)
            ?? throw new DomainNotFoundException($"订单 {orderId} 不存在");

        order.TotalCent = total;
        order.UpdatedAt = updatedAt;
        order.ConfirmedBy ??= operatorId;

        _repos.Orders.Update(order, orderId);
        return order;
    }
}

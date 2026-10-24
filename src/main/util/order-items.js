/**
 * 订单明细的"有效数量"计算。
 *
 * 模型（大排档实际场景）：
 *   原始行 NORMAL  → 有效数量 = qty - 已退份数
 *   加菜行 ADD     → 有效数量 = change_qty（客人后加的菜）
 *   退菜行 VOID    → 有效数量恒为 0（它只是留痕，用于出退菜单与审计）
 *
 * 之所以不物理删除行：厨房可能已经按原单出过菜，
 * 直接删掉会让"退了什么、退了几份、谁退的"彻底丢失。
 */

export const CHANGE_TYPE = {
  NORMAL: 'NORMAL',
  ADD: 'ADD',
  VOID: 'VOID'
}

export const CHANGE_TYPE_TEXT = {
  NORMAL: '原始',
  ADD: '加菜',
  VOID: '退菜'
}

/** 判断某行是否为"临时自定义菜品"（菜单里没有，手工输入名称与金额） */
export function isCustomItem(row) {
  return !!row?.is_custom
}

/** 单行有效数量 */
export function effectiveQty(row) {
  if (!row) return 0
  if (row.change_type === CHANGE_TYPE.VOID) return 0
  if (row.change_type === CHANGE_TYPE.ADD) {
    // 加菜行同样可以被退（客人后加的菜也可能不要），
    // 所以 effective_amount 必须扣掉针对这一行的退菜数。
    // 早期这里没扣，导致"退了加菜但金额不变"，看着像退不掉。
    const qty = Math.max(0, Number(row.change_qty ?? row.qty) || 0)
    const voided = Math.max(0, Number(row.voided_qty) || 0)
    return Math.max(0, qty - voided)
  }
  const qty = Math.max(0, Number(row.qty) || 0)
  const voided = Math.max(0, Number(row.voided_qty) || 0)
  return Math.max(0, qty - voided)
}

/** 单行有效金额 */
export function effectiveAmount(row) {
  return Math.round(Number(row?.price_cent || 0) * effectiveQty(row))
}

/**
 * 给明细集合补上有效数量/金额，并汇总整单。
 * @param {Array<object>} items 同一订单的明细（按展示顺序）
 */
export function decorateItems(items = []) {
  const voidedByRef = new Map()
  for (const row of items) {
    if (row.change_type !== CHANGE_TYPE.VOID) continue
    const ref = row.ref_item_id
    if (!ref) continue
    voidedByRef.set(ref, (voidedByRef.get(ref) || 0) + Math.max(0, Number(row.change_qty) || 0))
  }

  const decorated = items.map((row) => {
    const withVoided = {
      ...row,
      // 原始行与加菜行都可能被退，退菜数都要算上；
      // 退菜行自身是留痕，不参与"被退"统计。
      voided_qty: row.change_type === CHANGE_TYPE.VOID ? 0 : voidedByRef.get(row.id) || 0
    }
    const qty = effectiveQty(withVoided)
    return {
      ...withVoided,
      effective_qty: qty,
      effective_amount_cent: Math.round(Number(row.price_cent || 0) * qty),
      change_text: CHANGE_TYPE_TEXT[row.change_type] || row.change_type
    }
  })

  const summary = {
    /** 应收 = 所有有效金额之和（退菜不计，加菜计入） */
    total_cent: decorated.reduce((s, r) => s + r.effective_amount_cent, 0),
    /** 上桌菜品件数（给顾客小票用） */
    qty_total: decorated.reduce((s, r) => s + r.effective_qty, 0),
    /** 原始行数 / 加菜条数 / 退菜条数，用于界面上标注 */
    normal_count: decorated.filter((r) => r.change_type === CHANGE_TYPE.NORMAL).length,
    add_count: decorated.filter((r) => r.change_type === CHANGE_TYPE.ADD).length,
    void_count: decorated.filter((r) => r.change_type === CHANGE_TYPE.VOID).length
  }

  return { items: decorated, summary }
}

/** 展示顺序：临时菜品置顶（负数 seq），其余按 id */
export function sortKeyFor(row) {
  const seq = Number(row?.seq || 0)
  if (seq !== 0) return seq
  return Number(row?.id || 0)
}

/** 分类明细：原始单 / 加菜 / 退菜，供界面分区展示 */
export function groupItems(decoratedItems = []) {
  return {
    normal: decoratedItems.filter((r) => r.change_type === CHANGE_TYPE.NORMAL),
    added: decoratedItems.filter((r) => r.change_type === CHANGE_TYPE.ADD),
    voided: decoratedItems.filter((r) => r.change_type === CHANGE_TYPE.VOID)
  }
}

/**
 * 工单类型 → 需要出单的明细。
 *
 * 关键规则：
 *   NORMAL（首单）—— 只取**尚未出过单**的部分（printed_qty < qty）。
 *     原始行的 printed_qty 保持不变、永不累加，因此失败重试与部分打印都安全，
 *     不会出现"首单只打出来一半、标记却按整行记满"的漏打。
 *   ADD / VOID（加菜/退菜单）—— 取还没有出过工单的变更，并做两件收敛：
 *     1) 同批合并：同一次操作里的多个菜合成一张单，而不是一张张往外蹦纸；
 *     2) 出过工单的不再自动重出（哪怕那张单没打出去）——
 *        否则每点一次"出厨房单"就蹦一张纸，这正是补打逻辑混乱的根源。
 *        没打出去的单会留在工单列表里提示"未打出"，由收银员点补打重出。
 *
 * @param {Array<object>} items 订单明细（decorateItems 的产物）
 */
export function planKitchenTickets(items = []) {
  const plan = {
    [CHANGE_TYPE.NORMAL]: [],
    [CHANGE_TYPE.ADD]: [],
    [CHANGE_TYPE.VOID]: []
  }

  /**
   * 该变更行是否已经出过工单。
   * 注意区分两层含义：
   *   printed_ticket_id 有值 = 已生成过工单（可能没打出去）
   *   change_printed = 1     = 确实打出去了
   * 自动出单只看前者，避免连续失败时无限重出；重出请按工单补打。
   */
  const alreadyTried = (row) => !!row.printed_ticket_id

  for (const row of items) {
    // 两类明细不进厨房单：
    //   临时菜品（菜单里没有，让厨房口头确认）
    //   菜单里勾了「不参与厨房打印」的菜（如酒水、预包装食品）
    if (row.is_custom) continue
    if (!row.print_kitchen) continue

    if (row.change_type === CHANGE_TYPE.NORMAL) {
      if (Number(row.printed_qty || 0) < Number(row.qty || 0)) plan[CHANGE_TYPE.NORMAL].push(row)
      continue
    }

    if (row.change_type === CHANGE_TYPE.ADD || row.change_type === CHANGE_TYPE.VOID) {
      if (alreadyTried(row)) continue
      // 加菜行被退光了就不必再通知厨房加菜（否则厨房会做一道已经取消的菜）
      if (row.change_type === CHANGE_TYPE.ADD && Number(row.effective_qty ?? row.change_qty ?? 0) <= 0) continue
      plan[row.change_type].push(row)
    }
  }

  // 同批合并：同一次操作（changed_at 相同）里的变更合成一张单，
  // 避免"连着加了三个菜蹦三张纸"。
  for (const type of [CHANGE_TYPE.ADD, CHANGE_TYPE.VOID]) {
    const rows = plan[type]
    if (rows.length <= 1) continue
    const batches = [...new Set(rows.map((r) => r.changed_at).filter(Boolean))].sort()
    if (batches.length <= 1) continue
    // 多批混在一起时只保留**最新一批**，旧批交给操作员补打，避免历史变更重复送厨房。
    // 注意：没有时间戳的行（历史数据、外部手工写入）必须一并带上，
    // 否则会因为排序最前而被静默丢掉——那是漏打。
    const latest = batches[batches.length - 1]
    plan[type] = rows.filter((r) => !r.changed_at || r.changed_at === latest)
  }

  return plan
}

/** 工单将覆盖的明细行 id（用于打印成功后回写归属） */
export function ticketRowIds(plan) {
  const ids = []
  for (const type of [CHANGE_TYPE.NORMAL, CHANGE_TYPE.ADD, CHANGE_TYPE.VOID]) {
    for (const row of plan[type] || []) ids.push(row.id)
  }
  return ids
}

/** 工单标题（界面与日志共用） */
export const TICKET_TYPE_TEXT = {
  [CHANGE_TYPE.NORMAL]: '首单',
  [CHANGE_TYPE.ADD]: '加菜单',
  [CHANGE_TYPE.VOID]: '退菜单'
}

/** 尚未真正打出过的工单（用于界面提醒"有单没打出去"） */
export function failedTickets(tickets = []) {
  return tickets.filter((t) => t.status !== 'SUCCESS')
}

export { CHANGE_TYPE as ITEM_TYPE }


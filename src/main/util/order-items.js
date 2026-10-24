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
    return Math.max(0, Number(row.change_qty ?? row.qty) || 0)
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
      voided_qty: row.change_type === CHANGE_TYPE.NORMAL ? voidedByRef.get(row.id) || 0 : 0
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

/** 变更（加菜/退菜）中尚未打印厨房小票的行 */
export function pendingChangeItems(decoratedItems = []) {
  return decoratedItems.filter(
    (r) => (r.change_type === CHANGE_TYPE.ADD || r.change_type === CHANGE_TYPE.VOID) && !r.change_printed
  )
}

/** 原始行中尚未出厨房单的部分 */
export function pendingNormalItems(decoratedItems = []) {
  return decoratedItems.filter(
    (r) => r.change_type === CHANGE_TYPE.NORMAL && Number(r.printed_qty || 0) < Number(r.qty || 0)
  )
}

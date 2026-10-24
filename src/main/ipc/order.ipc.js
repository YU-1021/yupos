/**
 * 订单域通道。
 *
 * 明细变更采用**追加式留痕**，不做物理删除：
 *   原始行 NORMAL  —— 开单时写入
 *   加菜行 ADD     —— 每次加菜追加新行，可单独出一张厨房"加菜单"
 *   退菜行 VOID    —— 退菜不删原行，而是追加留痕行，可单独出一张厨房"退菜单"
 *
 * 好处：厨房已按原单出过菜时，退菜必须能通知到厨房；
 * 且"加了什么、退了什么、谁操作的"全部可追溯。
 *
 * 结算时给顾客的小票是**整合版**（只体现有效数量与最终金额），
 * 由 print 服务按 effective_qty 生成，与本文件的留痕结构解耦。
 *
 * 改单类操作一律只允许作用于「待支付」订单。
 */

import { IPC } from './channels.js'
import { badRequest, notFound, payStateError } from '../util/errors.js'
import { ORDER_STATUS, ORDER_STATUS_TEXT } from '@shared/ipc-contract.mjs'
import { formatDate, formatDateTime } from '../util/time.js'
import { normalizeTableNo } from '../util/order-input.js'
import { CHANGE_TYPE, effectiveQty, decorateItems } from '../util/order-items.js'

export function registerOrderHandlers(handle, ctx) {
  const { store, db, repos, config, logger, session, emit } = ctx

  function requireOperator(explicitId) {
    const id = Number(explicitId || session.operator?.id || 0)
    if (!id) throw badRequest('请先选择操作员')
    return id
  }

  /** 明细行规范化：以菜品当前价格为准重算，避免前端传错金额 */
  function normalizeItems(items = []) {
    if (!Array.isArray(items) || !items.length) throw badRequest('请至少选择一个菜品')
    return items.map((raw) => {
      // 临时自定义菜品：菜单里没有，名称与金额由收银员手输
      if (raw.isCustom || raw.is_custom) {
        const name = String(raw.name || raw.dishName || '').trim()
        if (!name) throw badRequest('临时菜品需要填写名称')
        const priceCent = Number(raw.priceCent ?? raw.price_cent)
        if (!Number.isFinite(priceCent) || priceCent < 0) throw badRequest('临时菜品金额不正确')
        const qty = Number(raw.qty ?? 1)
        if (!Number.isInteger(qty) || qty <= 0) throw badRequest('临时菜品数量必须是正整数')
        return {
          dish_id: null,
          dish_name: name.slice(0, 60),
          category_id: null,
          category_name: '临时菜品',
          price_cent: Math.round(priceCent),
          qty,
          amount_cent: Math.round(priceCent) * qty,
          remark: raw.remark ? String(raw.remark).slice(0, 200) : null,
          // 临时菜品不进厨房分单：菜单上没有的菜，让厨房口头确认更可靠
          print_kitchen: 0,
          kitchen_printer_id: null,
          is_custom: 1
        }
      }

      const dishId = Number(raw.dishId ?? raw.dish_id)
      const qty = Number(raw.qty ?? 1)
      if (!Number.isInteger(qty) || qty <= 0) throw badRequest('菜品数量必须是正整数')
      const dish = dishId ? store.getById('dish', dishId) : null
      if (!dish) throw notFound(`菜品不存在或已被删除（id=${dishId}）`)
      if (!dish.is_enabled) throw badRequest(`菜品「${dish.name}」已停售`)
      const category = store.getById('category', dish.category_id)
      const priceCent = Number(dish.price_cent)
      return {
        dish_id: dish.id,
        dish_name: dish.name,
        category_id: dish.category_id,
        category_name: category?.name || null,
        price_cent: priceCent,
        qty,
        amount_cent: priceCent * qty,
        remark: raw.remark ? String(raw.remark).slice(0, 200) : null,
        print_kitchen: dish.print_kitchen ? 1 : 0,
        kitchen_printer_id: dish.kitchen_printer_id ?? null,
        is_custom: 0
      }
    })
  }

  /** 取一张「可编辑」的订单（仅待支付） */
  function editableOrder(id) {
    const order = store.getById('order', id)
    if (!order) throw notFound('订单不存在')
    if (order.status === ORDER_STATUS.CANCELLED) throw payStateError('订单已作废，无法修改')
    if (order.status !== ORDER_STATUS.PENDING) {
      throw payStateError('订单已收款，不能改单；如需调整请先退款或撤销')
    }
    return order
  }

  /** 按"有效数量"重算并回写订单金额（退菜不计、加菜计入） */
  function recalcTotal(orderId) {
    const raw = db.all('SELECT * FROM order_item WHERE order_id = ?', [orderId])
    const { summary } = decorateItems(raw)
    db.run('UPDATE "order" SET total_cent = ?, updated_at = ? WHERE id = ?', [
      summary.total_cent,
      formatDateTime(),
      orderId
    ])
    return summary.total_cent
  }

  function detailWithMeta(orderId) {
    const detail = repos.orders.detail(orderId)
    return { ...detail, statusText: ORDER_STATUS_TEXT[detail.order.status] || detail.order.status }
  }

  /** 临时菜品置顶：取当前最小 seq 再减一（负数越小越靠前） */
  function nextTopSeq(orderId) {
    const minSeq = Number(db.scalar('SELECT IFNULL(MIN(seq), 0) AS s FROM order_item WHERE order_id = ?', [orderId]) || 0)
    return Math.min(0, minSeq) - 1
  }

  // ───────────────────────── 开单 ─────────────────────────

  handle(IPC.ORDER_CREATE, (payload = {}) => {
    const operatorId = requireOperator(payload.operatorId)
    const items = normalizeItems(payload.items)
    const totalCent = items.reduce((sum, it) => sum + it.amount_cent, 0)
    if (totalCent <= 0) throw badRequest('订单金额必须大于 0')
    const tableNo = normalizeTableNo(payload.tableNo)
    const now = formatDateTime()

    const result = db.tx(() => {
      const orderNo = store.nextOrderNo({
        prefix: config.app.orderNoPrefix || 'Y',
        date: formatDate()
      })
      const { id: orderId } = store.insert('order', {
        order_no: orderNo,
        table_no: tableNo,
        people_count: Number(payload.peopleCount || 0),
        total_cent: totalCent,
        paid_cent: 0,
        status: ORDER_STATUS.PENDING,
        operator_id: operatorId,
        remark: payload.remark ? String(payload.remark).slice(0, 200) : null,
        created_at: now
      })
      // 临时菜品按输入顺序置顶：从 -1 往下排
      let seq = 0
      for (const item of items) {
        const row = { ...item, order_id: orderId, change_type: CHANGE_TYPE.NORMAL, change_qty: 0, created_at: now }
        if (item.is_custom) row.seq = --seq
        store.insert('order_item', row)
      }
      return { orderId, orderNo }
    })

    logger.info(
      `开单成功 ${result.orderNo}：${items.length} 项，合计 ${(totalCent / 100).toFixed(2)} 元` +
        (tableNo ? `，桌号 ${tableNo}` : '')
    )
    emit?.('event:orderChanged', { orderId: result.orderId, status: ORDER_STATUS.PENDING, reason: 'created' })
    return detailWithMeta(result.orderId)
  })

  // ───────────────────────── 查询 ─────────────────────────

  handle(IPC.ORDER_LIST, (query = {}) => repos.orders.list(query))
  handle(IPC.ORDER_DETAIL, ({ id }) => detailWithMeta(id))
  handle(IPC.ORDER_DAILY_SUMMARY, ({ date } = {}) => repos.orders.dailySummary(date))
  handle(IPC.ORDER_OPEN_LIST, ({ tableNo, limit = 200 } = {}) => repos.orders.listOpen({ tableNo, limit }))

  // ───────────────────────── 改单（仅待支付） ─────────────────────────

  handle(IPC.ORDER_UPDATE, (payload = {}) => {
    const order = editableOrder(payload.id)
    const patch = { updated_at: formatDateTime() }
    if (payload.tableNo !== undefined) patch.table_no = normalizeTableNo(payload.tableNo)
    if (payload.peopleCount !== undefined) patch.people_count = Number(payload.peopleCount) || 0
    if (payload.remark !== undefined) {
      patch.remark = payload.remark ? String(payload.remark).slice(0, 200) : null
    }
    const keys = Object.keys(patch)
    db.run(
      `UPDATE "order" SET ${keys.map((k) => `"${k}" = ?`).join(', ')} WHERE id = ?`,
      [...keys.map((k) => patch[k]), order.id]
    )
    logger.info(`订单 ${order.order_no} 已改单：${keys.filter((k) => k !== 'updated_at').join(', ')}`)
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'updated' })
    return detailWithMeta(order.id)
  })

  /**
   * 加菜：**追加新行**（change_type=ADD），不合并进原始行。
   * 因为加菜需要单独送一张厨房"加菜单"，合并后厨房无法区分哪些是后加的。
   * 同菜品同备注在一次加菜里仍会合并，避免手抖点两次变成两行。
   */
  handle(IPC.ORDER_ADD_ITEMS, (payload = {}) => {
    const operatorId = requireOperator(payload.operatorId)
    const order = editableOrder(payload.orderId)
    const items = normalizeItems(payload.items)
    const now = formatDateTime()
    // 临时菜品仍需置顶：申请一段更小的 seq 区间供本次加菜使用
    let topSeq = 0

    db.tx(() => {
      for (const item of items) {
        const isCustom = item.is_custom ? 1 : 0
        let seq = 0
        if (isCustom) {
          if (topSeq === 0) topSeq = nextTopSeq(order.id)
          seq = topSeq--
        }
        const row = {
          ...item,
          order_id: order.id,
          change_type: CHANGE_TYPE.ADD,
          change_qty: item.qty,
          change_printed: 0,
          is_custom: isCustom,
          // 临时菜品不进厨房单
          print_kitchen: isCustom ? 0 : item.print_kitchen,
          seq,
          changed_by: operatorId,
          changed_at: now,
          created_at: now
        }
        store.insert('order_item', row)
      }
      recalcTotal(order.id)
    })

    const total = store.getById('order', order.id).total_cent
    logger.info(
      `订单 ${order.order_no} 加菜 ${items.length} 项（操作员 #${operatorId}），现合计 ${(total / 100).toFixed(2)} 元`
    )
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'addItems' })
    return detailWithMeta(order.id)
  })

  /**
   * 退菜：不删除原行，追加 VOID 留痕行，可单独出一张厨房"退菜单"。
   * @param {{ orderId:number, itemId:number, qty?:number, operatorId?:number, reason?:string }} payload
   */
  handle(IPC.ORDER_VOID_ITEM, (payload = {}) => {
    const operatorId = requireOperator(payload.operatorId)
    const order = editableOrder(payload.orderId)
    const item = db.get('SELECT * FROM order_item WHERE id = ? AND order_id = ?', [payload.itemId, order.id])
    if (!item) throw notFound('该菜品不在本单中')
    if (item.change_type === CHANGE_TYPE.VOID) throw badRequest('这是一条退菜留痕，不能再退')

    const remaining = effectiveQty(decorateItems([item]).items[0])
    if (remaining <= 0) throw badRequest('该菜品已全部退掉')

    const qty = payload.qty === undefined ? remaining : Number(payload.qty)
    if (!Number.isInteger(qty) || qty <= 0) throw badRequest('退菜份数必须是正整数')
    if (qty > remaining) throw badRequest(`最多只能退 ${remaining} 份`)

    const now = formatDateTime()
    db.tx(() => {
      store.insert('order_item', {
        order_id: order.id,
        dish_id: item.dish_id,
        dish_name: item.dish_name,
        category_id: item.category_id,
        category_name: item.category_name,
        price_cent: item.price_cent,
        qty: qty,
        amount_cent: item.price_cent * qty,
        remark: payload.reason ? String(payload.reason).slice(0, 200) : item.remark,
        print_kitchen: item.print_kitchen,
        kitchen_printer_id: item.kitchen_printer_id,
        printed_qty: 0,
        change_type: CHANGE_TYPE.VOID,
        change_qty: qty,
        change_printed: 0,
        ref_item_id: item.id,
        is_custom: item.is_custom,
        changed_by: operatorId,
        changed_at: now,
        created_at: now
      })
      recalcTotal(order.id)
    })

    logger.warn(
      `订单 ${order.order_no} 退菜「${item.dish_name}」${qty} 份（操作员 #${operatorId}${
        payload.reason ? `，原因：${payload.reason}` : ''
      }）`
    )
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'voidItem' })
    return detailWithMeta(order.id)
  })

  /** 撤销退菜：把误操作的 VOID 留痕行去掉，菜品数量恢复 */
  handle(IPC.ORDER_UNVOID_ITEM, (payload = {}) => {
    const operatorId = requireOperator(payload.operatorId)
    const order = editableOrder(payload.orderId)
    const row = db.get('SELECT * FROM order_item WHERE id = ? AND order_id = ?', [payload.voidItemId, order.id])
    if (!row) throw notFound('退菜记录不存在')
    if (row.change_type !== CHANGE_TYPE.VOID) throw badRequest('只能撤销退菜记录')
    if (row.change_printed) {
      logger.warn(`退菜单已打印过，撤销后请重新出一张加菜单通知厨房（订单 ${order.order_no}）`)
    }
    db.tx(() => {
      db.run('DELETE FROM order_item WHERE id = ?', [row.id])
      recalcTotal(order.id)
    })
    logger.info(`订单 ${order.order_no} 撤销退菜「${row.dish_name}」${row.change_qty} 份（操作员 #${operatorId}）`)
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'unvoidItem' })
    return detailWithMeta(order.id)
  })

  /** 修改单行备注（如客人改口要少辣） */
  handle(IPC.ORDER_SET_ITEM_REMARK, ({ orderId, itemId, remark } = {}) => {
    const order = editableOrder(orderId)
    const item = db.get('SELECT * FROM order_item WHERE id = ? AND order_id = ?', [itemId, order.id])
    if (!item) throw notFound('该菜品不在本单中')
    db.run('UPDATE order_item SET remark = ? WHERE id = ?', [
      remark ? String(remark).slice(0, 200) : null,
      itemId
    ])
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'itemRemark' })
    return detailWithMeta(order.id)
  })

  // ───────────────────────── 作废 / 状态 ─────────────────────────

  handle(IPC.ORDER_CANCEL, ({ id, operatorId, reason }) => {
    const opId = requireOperator(operatorId)
    if (!reason || !String(reason).trim()) throw badRequest('请填写作废原因')
    const order = store.getById('order', id)
    if (!order) throw notFound('订单不存在')
    if (order.status === ORDER_STATUS.CANCELLED) throw badRequest('订单已作废')
    if (order.status !== ORDER_STATUS.PENDING) {
      throw payStateError('订单已收款，不能直接作废，请先走退款/撤销流程')
    }
    const now = formatDateTime()
    db.tx(() => {
      db.run(
        `UPDATE "order" SET status = ?, cancelled_at = ?, cancel_reason = ?, updated_at = ?
         WHERE id = ?`,
        [ORDER_STATUS.CANCELLED, now, String(reason).slice(0, 200), now, id]
      )
      db.run(
        `UPDATE pay_transaction SET status = 'FAIL', err_code_des = '订单已作废', finished_at = ?, updated_at = ?
         WHERE order_id = ? AND status IN ('INIT','WAITING')`,
        [now, now, id]
      )
    })
    const operator = store.getById('operator', opId)
    logger.warn(`订单 ${order.order_no} 已作废，操作员=${operator?.name || opId}，原因=${reason}`)
    emit?.('event:orderChanged', { orderId: id, status: ORDER_STATUS.CANCELLED, reason: 'cancelled' })
    return detailWithMeta(id)
  })

  handle(IPC.ORDER_SET_STATUS, ({ id, status, operatorId }) => {
    const opId = requireOperator(operatorId)
    const allowed = [ORDER_STATUS.PAID, ORDER_STATUS.MAKING, ORDER_STATUS.DONE]
    if (!allowed.includes(status)) throw badRequest(`不支持的订单状态：${status}`)
    const order = store.getById('order', id)
    if (!order) throw notFound('订单不存在')
    if (order.status === ORDER_STATUS.CANCELLED) throw badRequest('订单已作废，不能变更状态')
    if (status === ORDER_STATUS.PAID && order.status !== ORDER_STATUS.PENDING) {
      throw payStateError('该订单已完成收款，如需补录请使用收款页的现金收款')
    }

    const now = formatDateTime()
    const patch = { status, updated_at: now }
    if (status === ORDER_STATUS.DONE) patch.done_at = now
    if (status === ORDER_STATUS.PAID) {
      patch.paid_at = now
      // 以当前有效金额为准（可能开单后退过菜）
      const raw = db.all('SELECT * FROM order_item WHERE order_id = ?', [id])
      const { summary } = decorateItems(raw)
      patch.paid_cent = summary.total_cent
      patch.total_cent = summary.total_cent
    }
    const keys = Object.keys(patch)
    db.run(
      `UPDATE "order" SET ${keys.map((k) => `"${k}" = ?`).join(', ')} WHERE id = ?`,
      [...keys.map((k) => patch[k]), id]
    )
    logger.info(`订单 ${order.order_no} 状态变更 ${order.status} → ${status}（操作员 #${opId}）`)
    emit?.('event:orderChanged', { orderId: id, status, reason: 'status' })
    return detailWithMeta(id)
  })
}

/**
 * 订单域通道。
 *
 * 影响订单金额与菜品的写入操作，一律只允许作用于「待支付」订单；
 * 已收款订单必须走退款/撤销流程，避免账目与实际收款脱节。
 *
 * 待实现（P4/P5）：开始制作/完成的状态流转、重打小票与厨房分单的实体排版。
 */

import { IPC } from './channels.js'
import { badRequest, notFound, payStateError } from '../util/errors.js'
import { ORDER_STATUS, ORDER_STATUS_TEXT } from '@shared/ipc-contract.mjs'
import { formatDate, formatDateTime } from '../util/time.js'
import { normalizeTableNo } from '../util/order-input.js'

export function registerOrderHandlers(handle, ctx) {
  const { store, db, repos, config, logger, session, emit } = ctx

  function requireOperator(explicitId) {
    const id = Number(explicitId || session.operator?.id || 0)
    if (!id) throw badRequest('请先选择操作员')
    return id
  }

  /** 桌号：大排档只需纯数字（1、2、3…），也允许留空（打包带走） */

  /** 明细行规范化：以菜品当前价格为准重算，避免前端传错金额 */
  function normalizeItems(items = []) {
    if (!Array.isArray(items) || !items.length) throw badRequest('请至少选择一个菜品')
    return items.map((raw) => {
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
        kitchen_printer_id: dish.kitchen_printer_id ?? null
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

  /** 重算并回写订单金额 */
  function recalcTotal(orderId) {
    const total = Number(
      db.scalar('SELECT IFNULL(SUM(amount_cent), 0) AS s FROM order_item WHERE order_id = ?', [orderId]) || 0
    )
    db.run('UPDATE "order" SET total_cent = ?, updated_at = ? WHERE id = ?', [
      total,
      formatDateTime(),
      orderId
    ])
    return total
  }

  function detailWithMeta(orderId) {
    const detail = repos.orders.detail(orderId)
    return { ...detail, statusText: ORDER_STATUS_TEXT[detail.order.status] || detail.order.status }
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
      for (const item of items) {
        store.insert('order_item', { ...item, order_id: orderId, created_at: now })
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

  /** 待支付订单：点单取单与收银台共用 */
  handle(IPC.ORDER_OPEN_LIST, ({ tableNo, limit = 200 } = {}) =>
    repos.orders.listOpen({ tableNo, limit })
  )

  // ───────────────────────── 改单（仅待支付） ─────────────────────────

  /** 修改桌号/人数/整单备注 */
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
   * 加菜：同一菜品已存在则合并数量，否则新增一行。
   * 新行 printed_qty = 0，因此后续厨房分单只会打新增部分。
   */
  handle(IPC.ORDER_ADD_ITEMS, (payload = {}) => {
    const order = editableOrder(payload.orderId)
    const items = normalizeItems(payload.items)
    const now = formatDateTime()

    db.tx(() => {
      for (const item of items) {
        // 只有"同菜品 + 同备注 + 尚未出厨房单"才合并到同一行：
        // 备注不同意味着做法不同（少辣 vs 正常），合并会导致厨房做错。
        const existing = db.get(
          `SELECT * FROM order_item
           WHERE order_id = ? AND dish_id = ? AND IFNULL(remark, '') = IFNULL(?, '') AND printed_qty = 0
           ORDER BY id DESC LIMIT 1`,
          [order.id, item.dish_id, item.remark]
        )
        if (existing) {
          db.run('UPDATE order_item SET qty = ?, amount_cent = ? WHERE id = ?', [
            existing.qty + item.qty,
            existing.amount_cent + item.amount_cent,
            existing.id
          ])
        } else {
          store.insert('order_item', { ...item, order_id: order.id, created_at: now })
        }
      }
      recalcTotal(order.id)
    })

    const total = store.getById('order', order.id).total_cent
    logger.info(`订单 ${order.order_no} 加菜 ${items.length} 项，现合计 ${(total / 100).toFixed(2)} 元`)
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'items' })
    return detailWithMeta(order.id)
  })

  /** 删除某行明细（仅待支付） */
  handle(IPC.ORDER_REMOVE_ITEM, ({ orderId, itemId }) => {
    const order = editableOrder(orderId)
    const item = db.get('SELECT * FROM order_item WHERE id = ? AND order_id = ?', [itemId, orderId])
    if (!item) throw notFound('该菜品不在本单中')
    if (item.printed_qty > 0) {
      logger.warn(`订单 ${order.order_no} 删除已打厨房单的菜品「${item.dish_name}」，请通知厨房取消`)
    }
    db.tx(() => {
      db.run('DELETE FROM order_item WHERE id = ?', [itemId])
      const left = Number(db.scalar('SELECT COUNT(*) AS c FROM order_item WHERE order_id = ?', [orderId]) || 0)
      if (left === 0) throw badRequest('订单至少需要一个菜品，如整单不要请直接作废')
      recalcTotal(orderId)
    })
    emit?.('event:orderChanged', { orderId: order.id, status: order.status, reason: 'items' })
    return detailWithMeta(orderId)
  })

  // ───────────────────────── 作废 ─────────────────────────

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
      // 未完成的支付流水一并关闭，避免悬挂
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

  // ───────────────────────── 状态流转 ─────────────────────────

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
      patch.paid_cent = order.total_cent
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

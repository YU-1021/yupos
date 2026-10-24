/**
 * 订单域通道。
 *
 * 本阶段（框架）已完成：
 *   - 建单（含菜品快照、厨房打印目标解析、金额服务端重算）
 *   - 列表 / 详情 / 当日汇总 / 作废（记录操作员与原因）
 * 待实现（P4/P5）：加菜、状态流转（开始制作/完成）、改桌号。
 */

import { IPC } from './channels.js'
import { badRequest, notFound, payStateError } from '../util/errors.js'
import { ORDER_STATUS, ORDER_STATUS_TEXT } from '@shared/ipc-contract.mjs'
import { formatDate, formatDateTime } from '../util/time.js'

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

  handle(IPC.ORDER_CREATE, (payload = {}) => {
    const operatorId = requireOperator(payload.operatorId)
    const items = normalizeItems(payload.items)
    const totalCent = items.reduce((sum, it) => sum + it.amount_cent, 0)
    if (totalCent <= 0) throw badRequest('订单金额必须大于 0')

    const now = formatDateTime()
    const result = db.tx(() => {
      const orderNo = store.nextOrderNo({
        prefix: config.app.orderNoPrefix || 'Y',
        date: formatDate()
      })
      const { id: orderId } = store.insert('order', {
        order_no: orderNo,
        table_no: payload.tableNo ? String(payload.tableNo).slice(0, 20) : null,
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
      `建单成功 ${result.orderNo}：${items.length} 个菜品，合计 ${(totalCent / 100).toFixed(2)} 元`
    )
    emit?.('event:orderChanged', { orderId: result.orderId, status: ORDER_STATUS.PENDING })

    return {
      ...repos.orders.detail(result.orderId),
      totalCent,
      statusText: ORDER_STATUS_TEXT[ORDER_STATUS.PENDING]
    }
  })

  handle(IPC.ORDER_LIST, (query = {}) => repos.orders.list(query))

  handle(IPC.ORDER_DETAIL, ({ id }) => repos.orders.detail(id))

  handle(IPC.ORDER_DAILY_SUMMARY, ({ date } = {}) => repos.orders.dailySummary(date))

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
    emit?.('event:orderChanged', { orderId: id, status: ORDER_STATUS.CANCELLED })
    return repos.orders.detail(id)
  })

  handle(IPC.ORDER_SET_STATUS, ({ id, status, operatorId }) => {
    const opId = requireOperator(operatorId)
    const allowed = [ORDER_STATUS.PAID, ORDER_STATUS.MAKING, ORDER_STATUS.DONE]
    if (!allowed.includes(status)) throw badRequest(`不支持的订单状态：${status}`)
    const order = store.getById('order', id)
    if (!order) throw notFound('订单不存在')
    if (order.status === ORDER_STATUS.CANCELLED) throw badRequest('订单已作废，不能变更状态')

    const now = formatDateTime()
    const patch = { status, updated_at: now }
    if (status === ORDER_STATUS.DONE) patch.done_at = now
    db.tx(() => {
      const keys = Object.keys(patch)
      db.run(
        `UPDATE "order" SET ${keys.map((k) => `"${k}" = ?`).join(', ')} WHERE id = ?`,
        [...keys.map((k) => patch[k]), id]
      )
    })
    logger.info(`订单 ${order.order_no} 状态变更 ${order.status} → ${status}（操作员 #${opId}）`)
    emit?.('event:orderChanged', { orderId: id, status })
    return repos.orders.detail(id)
  })

  handle(IPC.ORDER_ADD_ITEMS, () => {
    throw badRequest('加菜功能将在订单模块阶段实现')
  })
}

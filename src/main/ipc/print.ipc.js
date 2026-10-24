/**
 * 打印域通道。
 *
 * 语义划分（这是之前补打逻辑出问题的根源，现在明确区分）：
 *   print:kitchen       —— 出**还没出过**的厨房单（首单未打部分 / 未出单的加菜退菜）
 *   print:kitchenChange —— 同上，但只出指定类型：加菜单或退菜单
 *   print:ticketList    —— 列出该订单已生成的厨房工单（含"未打出"的）
 *   print:ticketReprint —— 补打指定工单，**不修改任何业务数据**
 */

import { IPC } from './channels.js'
import { badRequest } from '../util/errors.js'
import { CHANGE_TYPE } from '../util/order-items.js'

export function registerPrintHandlers(handle, ctx) {
  const { print, repos, session } = ctx

  const withOperator = (payload = {}) => {
    const hasExplicit = Object.prototype.hasOwnProperty.call(payload, 'operatorId')
    return {
      ...payload,
      operatorId: hasExplicit ? payload.operatorId : session.operator?.id ?? null
    }
  }

  const requireOrderId = (payload = {}) => {
    const orderId = Number(payload.orderId ?? payload.id)
    if (!orderId) throw badRequest('请指定要打印的订单')
    return { ...payload, orderId }
  }

  /** 顾客小票（整合版）：**仅结算后**，带价格，给顾客带走 */
  handle(IPC.PRINT_RECEIPT, (payload) => print.printReceipt(withOperator(requireOrderId(payload))))

  /**
   * 出菜单 / 加菜单：给顾客与服务员核对用，**不含任何价格**。
   *   slipType='ORDER' 出菜单（整单有效菜品）
   *   slipType='ADD'   加菜单（只列还没打过加菜单的加菜）
   */
  handle(IPC.PRINT_ORDER_SLIP, (payload) => {
    const body = requireOrderId(payload)
    const slipType = String(payload.slipType || 'ORDER').toUpperCase()
    if (!['ORDER', 'ADD'].includes(slipType)) {
      throw badRequest('slipType 只能是 ORDER（出菜单）或 ADD（加菜单）')
    }
    return print.printOrderSlip(withOperator({ ...body, slipType }))
  })

  /** 重打小票（小票上会标注"补打"） */
  handle(IPC.PRINT_REPRINT_RECEIPT, (payload) =>
    print.printReceipt(withOperator({ ...requireOrderId(payload), reprint: true }))
  )

  /** 出厨房单：只出还没出过的内容，不会重复打已经打过的单 */
  handle(IPC.PRINT_KITCHEN, (payload) =>
    print.printKitchenTickets(withOperator({ ...requireOrderId(payload), printMode: 'AUTO' }))
  )

  /** 只出加菜单或只出退菜单 */
  handle(IPC.PRINT_KITCHEN_CHANGE, (payload) => {
    const body = requireOrderId(payload)
    const type = String(payload.changeType || '').toUpperCase()
    if (![CHANGE_TYPE.ADD, CHANGE_TYPE.VOID].includes(type)) {
      throw badRequest('changeType 只能是 ADD（加菜单）或 VOID（退菜单）')
    }
    return print.printKitchenTickets(withOperator({ ...body, types: [type], printMode: 'MANUAL' }))
  })

  /** 该订单的厨房工单列表 */
  handle(IPC.PRINT_TICKET_LIST, (payload) => print.listTickets(requireOrderId(payload)))

  /** 补打指定工单（不动业务数据） */
  handle(IPC.PRINT_TICKET_REPRINT, (payload = {}) => {
    const ticketId = Number(payload.ticketId ?? payload.id)
    if (!ticketId) throw badRequest('请指定要补打的工单')
    return print.reprintTicket(withOperator({ ...payload, ticketId }))
  })

  handle(IPC.PRINT_LOGS, ({ orderId, limit = 100 } = {}) =>
    orderId ? repos.printJobs.listByOrder(orderId) : repos.printJobs.recent(limit)
  )
}

/**
 * 打印域通道。
 *
 * 顾客小票与厨房小票的实体排版都在主进程完成；
 * 若 RAW 投递失败，返回的 content 由渲染层用系统打印兜底。
 */

import { IPC } from './channels.js'
import { badRequest } from '../util/errors.js'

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

  /** 顾客小票（整合版）：结算后自动打印 */
  handle(IPC.PRINT_RECEIPT, (payload) => print.printReceipt(withOperator(requireOrderId(payload))))

  /** 重打小票（小票上会标注"补打"） */
  handle(IPC.PRINT_REPRINT_RECEIPT, (payload) =>
    print.printReceipt(withOperator({ ...requireOrderId(payload), reprint: true }))
  )

  /**
   * 厨房小票（分单）。
   * mode='pending' 只出未打印的（原始单未打部分 + 未打印的加菜/退菜）
   * mode='all'     强制补打全部
   */
  handle(IPC.PRINT_KITCHEN, (payload) => print.printKitchenTickets(withOperator(requireOrderId(payload))))

  /** 指定只打某类工单：加菜单 / 退菜单 单独出 */
  handle(IPC.PRINT_KITCHEN_CHANGE, (payload) => {
    const body = requireOrderId(payload)
    const type = String(payload.changeType || '').toUpperCase()
    if (!['ADD', 'VOID'].includes(type)) throw badRequest('changeType 只能是 ADD 或 VOID')
    return print.printKitchenTickets(withOperator({ ...body, types: [type] }))
  })

  handle(IPC.PRINT_LOGS, ({ orderId, limit = 100 } = {}) =>
    orderId ? repos.printJobs.listByOrder(orderId) : repos.printJobs.recent(limit)
  )
}

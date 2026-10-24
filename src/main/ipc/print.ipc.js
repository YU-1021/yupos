/**
 * 打印域通道。顾客小票 / 厨房分单的实体模板在 P4 阶段接入，
 * 当前提供打印日志查询与占位调用（明确抛出"未实现"，不静默失败）。
 */

import { IPC } from './channels.js'

export function registerPrintHandlers(handle, ctx) {
  const { print, repos } = ctx

  handle(IPC.PRINT_RECEIPT, () => print.printReceipt())
  handle(IPC.PRINT_REPRINT_RECEIPT, () => print.printReceipt())
  handle(IPC.PRINT_KITCHEN, () => print.printKitchenTickets())

  handle(IPC.PRINT_LOGS, ({ orderId, limit = 100 } = {}) =>
    orderId ? repos.printJobs.listByOrder(orderId) : repos.printJobs.recent(limit)
  )
}

/**
 * 支付域通道。业务逻辑全部在 pay.service.js，这里只做参数透传与返回裁剪。
 */

import { IPC } from './channels.js'
import { ORDER_STATUS_TEXT } from '@shared/ipc-contract.mjs'

export function registerPayHandlers(handle, ctx) {
  const { pay, repos, session } = ctx

  /**
   * 补齐操作员：
   *   - 未传 operatorId  → 用当前登录会话（收银台正常路径）
   *   - 显式传 null      → 视为"无操作员"，交由服务层拒绝
   *     （用于强制校验"人工确认必须记录操作员"）
   */
  const withOperator = (payload = {}) => {
    const hasExplicit = Object.prototype.hasOwnProperty.call(payload, 'operatorId')
    return {
      ...payload,
      operatorId: hasExplicit ? payload.operatorId : session.operator?.id ?? null
    }
  }

  /** 收款入口：由主进程按 method/默认模式决定走被扫还是出码 */
  handle(IPC.PAY_CREATE, (payload) => pay.create(withOperator(payload)))

  /** 付款码支付（被扫） */
  handle(IPC.PAY_MICROPAY, (payload) => pay.micropay(withOperator(payload)))

  /** 主动查询（remote=true 时同步向微信查询并落库） */
  handle(IPC.PAY_QUERY, (payload) => pay.query(payload))

  /** 撤销 */
  handle(IPC.PAY_REVERSE, (payload) => pay.reverse(withOperator(payload)))

  /** 静态码人工确认收款（强制记录操作员） */
  handle(IPC.PAY_CONFIRM_MANUAL, (payload) => pay.confirmManual(withOperator(payload)))

  /** 收款页状态汇总 */
  handle(IPC.PAY_STATUS, async (payload) => {
    const result = await pay.status(payload)
    return {
      ...result,
      statusText: ORDER_STATUS_TEXT[result.order?.status] || result.order?.status
    }
  })

  handle(IPC.PAY_LOG_LIST, ({ outTradeNo, limit = 100 } = {}) =>
    outTradeNo ? repos.payLogs.listByOutTradeNo(outTradeNo, limit) : repos.payLogs.recent(limit)
  )
}

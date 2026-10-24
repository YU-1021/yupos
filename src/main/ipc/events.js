/**
 * 业务事件推送封装。渲染进程通过 preload 的 on(channel, cb) 订阅。
 */

import { EVENTS } from '@shared/ipc-contract.mjs'

export function createEventBus(ctx) {
  return {
    payProgress(payload) {
      ctx.emit(EVENTS.PAY_PROGRESS, { at: Date.now(), ...payload })
    },
    printResult(payload) {
      ctx.emit(EVENTS.PRINT_RESULT, { at: Date.now(), ...payload })
    },
    orderChanged(payload) {
      ctx.emit(EVENTS.ORDER_CHANGED, { at: Date.now(), ...payload })
    },
    notice(level, message, extra = {}) {
      ctx.notice(level, message, extra)
    }
  }
}

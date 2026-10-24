/**
 * IPC 统一注册入口。
 */

import { registerAppHandlers } from './app.ipc.js'
import { registerSettingHandlers } from './setting.ipc.js'
import { registerMenuHandlers } from './menu.ipc.js'
import { registerPrinterHandlers } from './printer.ipc.js'
import { registerOrderHandlers } from './order.ipc.js'
import { registerPayHandlers } from './pay.ipc.js'
import { registerPrintHandlers } from './print.ipc.js'

export function registerAllIpc(ipc, ctx) {
  const groups = [
    ['app', registerAppHandlers],
    ['setting', registerSettingHandlers],
    ['menu', registerMenuHandlers],
    ['printer', registerPrinterHandlers],
    ['order', registerOrderHandlers],
    ['pay', registerPayHandlers],
    ['print', registerPrintHandlers]
  ]

  for (const [name, register] of groups) {
    try {
      register(ipc.handle, ctx)
      ctx.logger.debug(`IPC 域注册完成: ${name}`)
    } catch (err) {
      ctx.logger.error(`IPC 域注册失败: ${name}`, err?.stack || err?.message)
      throw err
    }
  }

  ctx.logger.info(`IPC 通道注册完成，共 ${ipc.channels().length} 个`)
  return ipc.channels()
}

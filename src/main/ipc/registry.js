/**
 * IPC 注册表：统一 handle 包装、错误归一化、耗时日志。
 *
 * 约定：
 *  - 渲染进程只用 invoke/handle 做请求-应答，返回 { ok, data } / { ok, error }；
 *  - 主进程 → 渲染进程 用 ctx.emit 推送事件；
 *  - 所有业务异常抛 AppError，其余异常统一兜底为 INTERNAL 并写日志。
 */

import { ipcMain } from 'electron'
import { normalizeError } from '../util/errors.js'

export function createIpcRegistry(ctx) {
  const handlers = new Map()

  const handle = (channel, fn, options = {}) => {
    if (handlers.has(channel)) {
      throw new Error(`IPC 通道重复注册: ${channel}`)
    }
    const wrapped = async (event, ...args) => {
      const startedAt = Date.now()
      try {
        const data = await fn(args.length <= 1 ? args[0] : args, { event, ctx })
        const cost = Date.now() - startedAt
        if (cost > (options.slowMs ?? 500)) {
          ctx.logger.warn(`IPC 慢调用 ${channel} 耗时 ${cost}ms`)
        } else {
          ctx.logger.debug(`IPC ${channel} ok (${cost}ms)`)
        }
        return { ok: true, data: data === undefined ? null : data }
      } catch (err) {
        const error = normalizeError(err, ctx.logger)
        ctx.logger.warn(`IPC ${channel} 失败: [${error.code}] ${error.message}`)
        return { ok: false, error }
      }
    }
    handlers.set(channel, wrapped)
    ipcMain.handle(channel, wrapped)
    return wrapped
  }

  const group = (prefix, register) => {
    register((channel, fn, options) => handle(channel, fn, options), ctx)
    ctx.logger.debug(`IPC 分组已注册: ${prefix}（累计 ${handlers.size} 个通道）`)
  }

  const dispose = () => {
    for (const channel of handlers.keys()) ipcMain.removeHandler(channel)
    handlers.clear()
  }

  return {
    handle,
    group,
    dispose,
    channels: () => [...handlers.keys()],
    /** 仅供自检使用：直接调用已注册的通道处理器 */
    handlerFor: (channel) => handlers.get(channel),
    invoke: async (channel, payload) => {
      const fn = handlers.get(channel)
      if (!fn) throw new Error(`未注册的通道: ${channel}`)
      return fn(null, payload)
    }
  }
}

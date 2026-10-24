/**
 * 统一业务错误。
 * 主进程 IPC 层捕获后转为 { ok:false, error:{ code, message, detail } } 契约。
 */

import { ERROR_CODES } from '@shared/ipc-contract.mjs'

export class AppError extends Error {
  /**
   * @param {string} code ERROR_CODES 之一
   * @param {string} message 面向收银员的中文提示
   * @param {object} [options] { detail, cause, expose }
   */
  constructor(code, message, options = {}) {
    super(message)
    this.name = 'AppError'
    this.code = code || ERROR_CODES.INTERNAL
    this.detail = options.detail ?? null
    this.expose = options.expose !== false
    if (options.cause) this.cause = options.cause
  }

  toJSON() {
    return { code: this.code, message: this.message, detail: this.detail }
  }
}

export const badRequest = (msg, detail) => new AppError(ERROR_CODES.BAD_REQUEST, msg, { detail })
export const notFound = (msg, detail) => new AppError(ERROR_CODES.NOT_FOUND, msg, { detail })
export const conflict = (msg, detail) => new AppError(ERROR_CODES.CONFLICT, msg, { detail })
export const dbError = (msg, detail) => new AppError(ERROR_CODES.DB_ERROR, msg, { detail })
export const printError = (msg, detail) => new AppError(ERROR_CODES.PRINT_ERROR, msg, { detail })
export const payConfigError = (msg, detail) =>
  new AppError(ERROR_CODES.PAY_CONFIG_ERROR, msg, { detail })
export const payNetworkError = (msg, detail) =>
  new AppError(ERROR_CODES.PAY_NETWORK_ERROR, msg, { detail })
export const payStateError = (msg, detail) =>
  new AppError(ERROR_CODES.PAY_STATE_ERROR, msg, { detail })
export const notImplemented = (msg, detail) =>
  new AppError(ERROR_CODES.NOT_IMPLEMENTED, msg, { detail })

/** 把任意异常归一化为可安全返回给渲染进程的对象 */
export function normalizeError(err, logger) {
  if (err instanceof AppError) {
    return { code: err.code, message: err.message, detail: err.detail }
  }
  const message = err?.message || String(err)
  logger?.error('未处理的异常:', err?.stack || message)
  return {
    code: ERROR_CODES.INTERNAL,
    message: '程序内部错误，请查看日志',
    detail: message
  }
}

/** 简易断言 */
export function assert(condition, error) {
  if (!condition) throw error instanceof Error ? error : badRequest(String(error))
}

/**
 * 通道白名单：preload 用它校验渲染进程请求，避免任意通道调用。
 * 与 shared/ipc-contract.mjs 的 IPC / EVENTS 保持同步。
 */

import { IPC, EVENTS } from './ipc-contract.mjs'

/** handler 未登记但确需暴露的通道 */
const EXTRA_INVOKE = ['setting:setMany', 'setting:reset']

export const INVOKE_CHANNELS = Object.freeze([
  ...Object.values(IPC),
  ...EXTRA_INVOKE
])

export const EVENT_CHANNELS = Object.freeze(Object.values(EVENTS))

const invokeSet = new Set(INVOKE_CHANNELS)
const eventSet = new Set(EVENT_CHANNELS)

export const isInvokeChannel = (channel) => invokeSet.has(channel)
export const isEventChannel = (channel) => eventSet.has(channel)

/**
 * 预加载脚本：渲染进程唯一的特权入口。
 *
 * 安全约束：
 *  - 不向渲染进程暴露 ipcRenderer 原对象；
 *  - 所有 invoke/on 通道必须在 shared/channels.mjs 白名单内；
 *  - 只透出可结构化克隆的数据（返回 { ok, data } / { ok, error }）。
 */

import { contextBridge, ipcRenderer } from 'electron'
import { IPC, EVENTS } from '@shared/ipc-contract.mjs'
import { INVOKE_CHANNELS, EVENT_CHANNELS, isInvokeChannel, isEventChannel } from '@shared/channels.mjs'

const invoke = async (channel, payload) => {
  if (!isInvokeChannel(channel)) {
    return { ok: false, error: { code: 'BAD_REQUEST', message: `未授权的通道: ${channel}` } }
  }
  try {
    return await ipcRenderer.invoke(channel, payload)
  } catch (err) {
    return { ok: false, error: { code: 'IPC_ERROR', message: err?.message || String(err) } }
  }
}

/** 订阅主进程事件，返回取消订阅函数 */
const on = (channel, callback) => {
  if (!isEventChannel(channel)) {
    throw new Error(`未授权的事件通道: ${channel}`)
  }
  const listener = (_event, payload) => {
    try {
      callback(payload)
    } catch (err) {
      console.error(`[preload] 事件回调异常 ${channel}:`, err)
    }
  }
  ipcRenderer.on(channel, listener)
  return () => ipcRenderer.removeListener(channel, listener)
}

const api = {
  // 元信息
  channels: { invoke: INVOKE_CHANNELS, events: EVENT_CHANNELS },

  // 系统
  appInfo: () => invoke(IPC.APP_INFO),
  health: () => invoke(IPC.APP_HEALTH),
  exportDiagnostics: () => invoke(IPC.APP_EXPORT_DIAGNOSTICS),
  backupDatabase: () => invoke(IPC.APP_BACKUP_DATABASE),
  outputDir: () => invoke(IPC.APP_OUTPUT_DIR),

  // 会话 / 操作员
  session: {
    get: () => invoke(IPC.SESSION_GET),
    setOperator: (operatorId) => invoke(IPC.SESSION_SET_OPERATOR, { operatorId }),
    login: (name, password) => invoke(IPC.OPERATOR_LOGIN, { name, password }),
    list: () => invoke(IPC.OPERATOR_LIST),
    save: (payload) => invoke(IPC.OPERATOR_SAVE, payload),
    remove: (id) => invoke(IPC.OPERATOR_REMOVE, { id })
  },

  // 配置
  setting: {
    all: () => invoke(IPC.SETTING_ALL),
    setMode: (mode) => invoke(IPC.SETTING_SET_MODE, { mode }),
    mode: () => invoke(IPC.SETTING_MODE),
    get: (key, fallback = null) => invoke(IPC.SETTING_GET, { key, fallback }),
    set: (key, value) => invoke(IPC.SETTING_SET, { key, value }),
    setMany: (patch) => invoke('setting:setMany', patch),
    reset: () => invoke('setting:reset')
  },

  // 菜单
  menu: {
    categories: (query) => invoke(IPC.CATEGORY_LIST, query),
    saveCategory: (payload) => invoke(IPC.CATEGORY_SAVE, payload),
    removeCategory: (id) => invoke(IPC.CATEGORY_REMOVE, { id }),
    dishes: (query) => invoke(IPC.DISH_LIST, query),
    dish: (id) => invoke(IPC.DISH_GET, { id }),
    saveDish: (payload) => invoke(IPC.DISH_SAVE, payload),
    removeDish: (id) => invoke(IPC.DISH_REMOVE, { id }),
    lookupByCode: (code) => invoke(IPC.DISH_LOOKUP_CODE, { code })
  },

  // 打印机
  printer: {
    list: () => invoke(IPC.PRINTER_LIST),
    systemList: () => invoke(IPC.PRINTER_SYSTEM_LIST),
    save: (payload) => invoke(IPC.PRINTER_SAVE, payload),
    remove: (id) => invoke(IPC.PRINTER_REMOVE, { id }),
    test: (payload) => invoke(IPC.PRINTER_TEST, payload),
    simulateStatus: () => invoke(IPC.PRINTER_SIMULATE_STATUS),
    openSimulateDir: () => invoke(IPC.PRINTER_OPEN_SIMULATE_DIR),
    revealPath: (target) => invoke(IPC.PRINTER_REVEAL_PATH, { target }),
    openCashDrawer: (payload) => invoke(IPC.PRINTER_OPEN_CASH_DRAWER, payload),
    categoryMap: () => invoke(IPC.CATEGORY_PRINTER_LIST),
    saveCategoryMap: (categoryId, printerIds) =>
      invoke(IPC.CATEGORY_PRINTER_SAVE, { categoryId, printerIds })
  },

  // 订单
  order: {
    create: (payload) => invoke(IPC.ORDER_CREATE, payload),
    list: (query) => invoke(IPC.ORDER_LIST, query),
    openList: (query) => invoke(IPC.ORDER_OPEN_LIST, query),
    detail: (id) => invoke(IPC.ORDER_DETAIL, { id }),
    update: (payload) => invoke(IPC.ORDER_UPDATE, payload),
    cancel: (payload) => invoke(IPC.ORDER_CANCEL, payload),
    setStatus: (payload) => invoke(IPC.ORDER_SET_STATUS, payload),
    addItems: (payload) => invoke(IPC.ORDER_ADD_ITEMS, payload),
    voidItem: (payload) => invoke(IPC.ORDER_VOID_ITEM, payload),
    unvoidItem: (payload) => invoke(IPC.ORDER_UNVOID_ITEM, payload),
    setItemRemark: (payload) => invoke(IPC.ORDER_SET_ITEM_REMARK, payload),
    dailySummary: (date) => invoke(IPC.ORDER_DAILY_SUMMARY, { date })
  },

  // 支付
  pay: {
    create: (payload) => invoke(IPC.PAY_CREATE, payload),
    micropay: (payload) => invoke(IPC.PAY_MICROPAY, payload),
    query: (payload) => invoke(IPC.PAY_QUERY, payload),
    reverse: (payload) => invoke(IPC.PAY_REVERSE, payload),
    confirmManual: (payload) => invoke(IPC.PAY_CONFIRM_MANUAL, payload),
    status: (orderId) => invoke(IPC.PAY_STATUS, { orderId }),
    logs: (query) => invoke(IPC.PAY_LOG_LIST, query)
  },

  // 打印
  print: {
    receipt: (payload) => invoke(IPC.PRINT_RECEIPT, payload),
    orderSlip: (payload) => invoke(IPC.PRINT_ORDER_SLIP, payload),
    reprintReceipt: (payload) => invoke(IPC.PRINT_REPRINT_RECEIPT, payload),
    kitchen: (payload) => invoke(IPC.PRINT_KITCHEN, payload),
    kitchenChange: (payload) => invoke(IPC.PRINT_KITCHEN_CHANGE, payload),
    ticketList: (payload) => invoke(IPC.PRINT_TICKET_LIST, payload),
    ticketReprint: (payload) => invoke(IPC.PRINT_TICKET_REPRINT, payload),
    logs: (query) => invoke(IPC.PRINT_LOGS, query)
  },

  // 事件订阅
  on: {
    payProgress: (cb) => on(EVENTS.PAY_PROGRESS, cb),
    printResult: (cb) => on(EVENTS.PRINT_RESULT, cb),
    orderChanged: (cb) => on(EVENTS.ORDER_CHANGED, cb),
    notice: (cb) => on(EVENTS.APP_NOTICE, cb)
  },

  // 逃生舱：仍需白名单校验，便于调试新通道
  rawInvoke: invoke
}

contextBridge.exposeInMainWorld('yupos', api)
contextBridge.exposeInMainWorld('electronAPI', api) // 兼容常见命名

/**
 * 预加载桥接封装。
 *
 * 统一把 { ok, data } / { ok, error } 契约转换为：
 *   成功 → 直接返回 data
 *   失败 → 抛出带有 code/message 的 Error，并可选弹出提示
 */

const bridge = globalThis.yupos || globalThis.electronAPI || null

export const hasBridge = !!bridge

export class ApiError extends Error {
  constructor(error) {
    super(error?.message || '调用失败')
    this.name = 'ApiError'
    this.code = error?.code || 'UNKNOWN'
    this.detail = error?.detail || null
  }
}

export async function call(fn, { silent = false } = {}) {
  if (!bridge) {
    const err = new ApiError({ code: 'NO_BRIDGE', message: '预加载桥接未就绪（请在 Electron 中运行）' })
    if (!silent) console.error(err.message)
    throw err
  }
  const res = await fn(bridge)
  if (!res) throw new ApiError({ code: 'EMPTY_RESPONSE', message: '主进程未返回结果' })
  if (res.ok === true) return res.data
  const err = new ApiError(res.error)
  if (!silent) console.warn(`[api] ${err.code}: ${err.message}`)
  throw err
}

export const api = {
  // 系统
  appInfo: () => call((b) => b.appInfo()),
  health: () => call((b) => b.health()),
  exportDiagnostics: () => call((b) => b.exportDiagnostics()),
  backupDatabase: () => call((b) => b.backupDatabase()),
  outputDir: () => call((b) => b.outputDir()),

  // 会话
  session: {
    get: () => call((b) => b.session.get()),
    setOperator: (id) => call((b) => b.session.setOperator(id)),
    login: (name, password) => call((b) => b.session.login(name, password)),
    list: () => call((b) => b.session.list()),
    save: (payload) => call((b) => b.session.save(payload)),
    remove: (id) => call((b) => b.session.remove(id))
  },

  // 配置
  setting: {
    all: () => call((b) => b.setting.all()),
    setMode: (mode) => call((b) => b.setting.setMode(mode)),
    mode: () => call((b) => b.setting.mode()),
    get: (key, fallback) => call((b) => b.setting.get(key, fallback)),
    set: (key, value) => call((b) => b.setting.set(key, value)),
    setMany: (patch) => call((b) => b.setting.setMany(patch)),
    reset: () => call((b) => b.setting.reset())
  },

  // 菜单
  menu: {
    categories: (query) => call((b) => b.menu.categories(query)),
    saveCategory: (payload) => call((b) => b.menu.saveCategory(payload)),
    removeCategory: (id) => call((b) => b.menu.removeCategory(id)),
    dishes: (query) => call((b) => b.menu.dishes(query)),
    dish: (id) => call((b) => b.menu.dish(id)),
    saveDish: (payload) => call((b) => b.menu.saveDish(payload)),
    removeDish: (id) => call((b) => b.menu.removeDish(id)),
    lookupByCode: (code) => call((b) => b.menu.lookupByCode(code))
  },

  // 打印机
  printer: {
    list: () => call((b) => b.printer.list()),
    systemList: () => call((b) => b.printer.systemList()),
    save: (payload) => call((b) => b.printer.save(payload)),
    remove: (id) => call((b) => b.printer.remove(id)),
    test: (payload) => call((b) => b.printer.test(payload)),
    simulateStatus: () => call((b) => b.printer.simulateStatus()),
    openSimulateDir: () => call((b) => b.printer.openSimulateDir()),
    revealPath: (target) => call((b) => b.printer.revealPath(target)),
    openCashDrawer: (payload) => call((b) => b.printer.openCashDrawer(payload)),
    categoryMap: () => call((b) => b.printer.categoryMap()),
    saveCategoryMap: (categoryId, printerIds) =>
      call((b) => b.printer.saveCategoryMap(categoryId, printerIds))
  },

  // 订单
  order: {
    create: (payload) => call((b) => b.order.create(payload)),
    list: (query) => call((b) => b.order.list(query)),
    openList: (query) => call((b) => b.order.openList(query)),
    detail: (id) => call((b) => b.order.detail(id)),
    update: (payload) => call((b) => b.order.update(payload)),
    cancel: (payload) => call((b) => b.order.cancel(payload)),
    setStatus: (payload) => call((b) => b.order.setStatus(payload)),
    addItems: (payload) => call((b) => b.order.addItems(payload)),
    voidItem: (payload) => call((b) => b.order.voidItem(payload)),
    unvoidItem: (payload) => call((b) => b.order.unvoidItem(payload)),
    setItemRemark: (payload) => call((b) => b.order.setItemRemark(payload)),
    dailySummary: (date) => call((b) => b.order.dailySummary(date))
  },

  // 支付
  pay: {
    create: (payload) => call((b) => b.pay.create(payload)),
    micropay: (payload) => call((b) => b.pay.micropay(payload)),
    query: (payload) => call((b) => b.pay.query(payload)),
    reverse: (payload) => call((b) => b.pay.reverse(payload)),
    confirmManual: (payload) => call((b) => b.pay.confirmManual(payload)),
    status: (orderId) => call((b) => b.pay.status(orderId)),
    logs: (query) => call((b) => b.pay.logs(query))
  },

  // 打印
  print: {
    receipt: (payload) => call((b) => b.print.receipt(payload)),
    orderSlip: (payload) => call((b) => b.print.orderSlip(payload)),
    reprintReceipt: (payload) => call((b) => b.print.reprintReceipt(payload)),
    kitchen: (payload) => call((b) => b.print.kitchen(payload)),
    kitchenChange: (payload) => call((b) => b.print.kitchenChange(payload)),
    ticketList: (payload) => call((b) => b.print.ticketList(payload)),
    ticketReprint: (payload) => call((b) => b.print.ticketReprint(payload)),
    logs: (query) => call((b) => b.print.logs(query))
  },

  /** 事件订阅；返回取消订阅函数 */
  on: (name, cb) => {
    if (!bridge?.on?.[name]) return () => {}
    return bridge.on[name](cb)
  }
}

export default api

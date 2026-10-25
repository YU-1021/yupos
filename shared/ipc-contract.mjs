/**
 * 统一 IPC 契约：渲染进程与主进程共用。
 *
 * 所有 invoke 通道返回 { ok: true, data } 或 { ok: false, error: { code, message, detail } }。
 * 业务异常请抛 AppError，其余异常由主进程统一兜底为 INTERNAL。
 */

export const IPC = {
  // 应用
  APP_INFO: 'app:info',
  APP_HEALTH: 'app:health',
  APP_EXPORT_DIAGNOSTICS: 'app:exportDiagnostics',
  APP_BACKUP_DATABASE: 'app:backupDatabase',
  /** 统一输出目录（诊断/备份/模拟打印） */
  APP_OUTPUT_DIR: 'app:outputDir',

  // 设置
  SETTING_ALL: 'setting:all',
  SETTING_GET: 'setting:get',
  SETTING_SET: 'setting:set',
  /** 切换运行模式（生产/模拟）——会连带派生打印与支付开关 */
  SETTING_SET_MODE: 'setting:setMode',
  /** 读取当前运行模式与派生状态 */
  SETTING_MODE: 'setting:mode',

  // 菜品分类
  CATEGORY_LIST: 'menu:categories',
  CATEGORY_SAVE: 'menu:category:save',
  CATEGORY_REMOVE: 'menu:category:remove',

  // 菜品
  DISH_LIST: 'menu:dishes',
  DISH_GET: 'menu:dish:get',
  DISH_SAVE: 'menu:dish:save',
  DISH_REMOVE: 'menu:dish:remove',
  DISH_LOOKUP_CODE: 'menu:dish:lookupCode',

  // 打印机
  PRINTER_LIST: 'printer:list',
  PRINTER_SYSTEM_LIST: 'printer:systemList',
  PRINTER_SAVE: 'printer:save',
  PRINTER_REMOVE: 'printer:remove',
  PRINTER_TEST: 'printer:test',
  PRINTER_SIMULATE_STATUS: 'printer:simulateStatus',
  PRINTER_OPEN_SIMULATE_DIR: 'printer:openSimulateDir',
  PRINTER_REVEAL_PATH: 'printer:revealPath',
  PRINTER_OPEN_CASH_DRAWER: 'printer:openCashDrawer',
  CATEGORY_PRINTER_LIST: 'printer:categoryMap',
  CATEGORY_PRINTER_SAVE: 'printer:categoryMap:save',

  // 订单
  ORDER_CREATE: 'order:create',
  ORDER_LIST: 'order:list',
  ORDER_OPEN_LIST: 'order:openList',
  ORDER_DETAIL: 'order:detail',
  ORDER_UPDATE: 'order:update',
  ORDER_CANCEL: 'order:cancel',
  ORDER_SET_STATUS: 'order:setStatus',
  ORDER_ADD_ITEMS: 'order:addItems',
  ORDER_VOID_ITEM: 'order:voidItem',
  ORDER_UNVOID_ITEM: 'order:unvoidItem',
  ORDER_SET_ITEM_REMARK: 'order:setItemRemark',
  ORDER_DAILY_SUMMARY: 'order:dailySummary',

  // 打印
  PRINT_RECEIPT: 'print:receipt',
  /** 出菜单/加菜单（给顾客核对，无价格） */
  PRINT_ORDER_SLIP: 'print:orderSlip',
  PRINT_KITCHEN: 'print:kitchen',
  PRINT_KITCHEN_CHANGE: 'print:kitchenChange',
  PRINT_TICKET_LIST: 'print:ticketList',
  PRINT_TICKET_REPRINT: 'print:ticketReprint',
  PRINT_REPRINT_RECEIPT: 'print:reprintReceipt',
  PRINT_LOGS: 'print:logs',

  // 微信支付（只保留"收银员扫顾客付款码"这一种：被扫 micropay）
  PAY_CREATE: 'pay:create',
  PAY_MICROPAY: 'pay:micropay',
  PAY_QUERY: 'pay:query',
  PAY_REVERSE: 'pay:reverse',
  PAY_STATUS: 'pay:status',
  PAY_LOG_LIST: 'pay:logs',

  // 操作员
  OPERATOR_LIST: 'operator:list',
  OPERATOR_SAVE: 'operator:save',
  OPERATOR_REMOVE: 'operator:remove',
  OPERATOR_LOGIN: 'operator:login',

  // 会话内状态
  SESSION_GET: 'session:get',
  SESSION_SET_OPERATOR: 'session:setOperator'
}

/** 主进程 → 渲染进程 的推送事件 */
export const EVENTS = {
  PAY_PROGRESS: 'event:pay:progress',
  PRINT_RESULT: 'event:print:result',
  ORDER_CHANGED: 'event:order:changed',
  APP_NOTICE: 'event:app:notice'
}

export const ERROR_CODES = {
  BAD_REQUEST: 'BAD_REQUEST',
  NOT_FOUND: 'NOT_FOUND',
  CONFLICT: 'CONFLICT',
  DB_ERROR: 'DB_ERROR',
  PRINT_ERROR: 'PRINT_ERROR',
  PAY_CONFIG_ERROR: 'PAY_CONFIG_ERROR',
  PAY_NETWORK_ERROR: 'PAY_NETWORK_ERROR',
  PAY_REJECTED: 'PAY_REJECTED',
  PAY_TIMEOUT: 'PAY_TIMEOUT',
  PAY_STATE_ERROR: 'PAY_STATE_ERROR',
  OPERATOR_REQUIRED: 'OPERATOR_REQUIRED',
  NOT_IMPLEMENTED: 'NOT_IMPLEMENTED',
  INTERNAL: 'INTERNAL'
}

/** 订单状态机（落库值 / 中文名一一对应） */
export const ORDER_STATUS = {
  PENDING: 'PENDING',
  PAID: 'PAID',
  MAKING: 'MAKING',
  DONE: 'DONE',
  CANCELLED: 'CANCELLED'
}

export const ORDER_STATUS_TEXT = {
  PENDING: '待支付',
  PAID: '已支付',
  MAKING: '制作中',
  DONE: '已完成',
  CANCELLED: '已取消'
}

/**
 * 支付方式（落库值 / 中文名）。
 *
 * 只有两种：现金、微信付款码（收银员扫顾客的付款码，即"被扫"）。
 * 早期还有第三种「静态码-人工确认」（顾客扫店内二维码 + 收银员手动确认），
 * 已按需求**整体移除**：顾客扫码自己输金额容易输错，且要靠人肉核对到账。
 */
export const PAY_METHOD = {
  CASH: 'CASH',
  WX_MICROPAY: 'WX_MICROPAY'
}

export const PAY_METHOD_TEXT = {
  CASH: '现金',
  WX_MICROPAY: '微信付款码'
}

/** 支付流水状态 */
export const PAY_STATUS = {
  INIT: 'INIT',
  WAITING: 'WAITING',
  SUCCESS: 'SUCCESS',
  FAIL: 'FAIL',
  TIMEOUT: 'TIMEOUT',
  REVERSED: 'REVERSED'
}

export const PRINT_JOB = {
  RECEIPT: 'receipt',
  KITCHEN: 'kitchen'
}

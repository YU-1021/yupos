/**
 * 表结构元数据：字段类型、可写性、默认值、枚举。
 * 供上层做参数校验与通用 CRUD 使用；新增业务表时在此登记即可。
 */

const T = {
  INT: 'int',
  TEXT: 'text',
  MONEY: 'money',
  BOOL: 'bool',
  ENUM: (values) => ({ type: 'enum', values })
}

export const TABLES = {
  category: {
    label: '菜品分类',
    unique: [['name']],
    fields: {
      id: { type: T.INT, pk: true },
      name: { type: T.TEXT, required: true, max: 30 },
      sort_no: { type: T.INT, default: 0 },
      is_enabled: { type: T.BOOL, default: 1 },
      created_at: { type: T.TEXT, readonly: true },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  dish: {
    label: '菜品',
    unique: [['name', 'category_id']],
    fields: {
      id: { type: T.INT, pk: true },
      category_id: { type: T.INT, required: true, ref: 'category' },
      name: { type: T.TEXT, required: true, max: 60 },
      code: { type: T.TEXT, max: 30 },
      price_cent: { type: T.MONEY, required: true, min: 0 },
      unit: { type: T.TEXT, max: 10, default: '份' },
      print_kitchen: { type: T.BOOL, default: 1 },
      kitchen_printer_id: { type: T.INT, ref: 'printer' },
      is_enabled: { type: T.BOOL, default: 1 },
      sort_no: { type: T.INT, default: 0 },
      remark: { type: T.TEXT, max: 200 },
      created_at: { type: T.TEXT, readonly: true },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  printer: {
    label: '打印机',
    unique: [['name', 'usage']],
    fields: {
      id: { type: T.INT, pk: true },
      name: { type: T.TEXT, required: true, max: 200 },
      usage: { type: T.ENUM(['receipt', 'kitchen']), default: 'kitchen' },
      paper_cols: { type: T.INT, default: 32, min: 16, max: 64 },
      cut_mode: { type: T.INT, default: 0, min: 0, max: 1 },
      is_default: { type: T.BOOL, default: 0 },
      is_enabled: { type: T.BOOL, default: 1 },
      remark: { type: T.TEXT, max: 200 },
      created_at: { type: T.TEXT, readonly: true },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  operator: {
    label: '操作员',
    unique: [['name']],
    fields: {
      id: { type: T.INT, pk: true },
      name: { type: T.TEXT, required: true, max: 30 },
      pwd_hash: { type: T.TEXT, hidden: true },
      role: { type: T.ENUM(['cashier', 'manager']), default: 'cashier' },
      is_enabled: { type: T.BOOL, default: 1 },
      last_login_at: { type: T.TEXT, readonly: true },
      created_at: { type: T.TEXT, readonly: true },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  "order": {
    label: '订单',
    fields: {
      id: { type: T.INT, pk: true },
      order_no: { type: T.TEXT, required: true, max: 32, readonly: true },
      table_no: { type: T.TEXT, max: 20 },
      people_count: { type: T.INT, default: 0, min: 0 },
      total_cent: { type: T.MONEY, default: 0, min: 0 },
      paid_cent: { type: T.MONEY, default: 0, min: 0 },
      status: { type: T.ENUM(['PENDING', 'PAID', 'MAKING', 'DONE', 'CANCELLED']), default: 'PENDING' },
      pay_method: { type: T.ENUM(['CASH', 'WX_MICROPAY', 'WX_STATIC_MANUAL']) },
      operator_id: { type: T.INT, ref: 'operator' },
      confirmed_by: { type: T.INT, ref: 'operator' },
      remark: { type: T.TEXT, max: 200 },
      created_at: { type: T.TEXT, readonly: true },
      paid_at: { type: T.TEXT, readonly: true },
      done_at: { type: T.TEXT, readonly: true },
      cancelled_at: { type: T.TEXT, readonly: true },
      cancel_reason: { type: T.TEXT, max: 200 },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  order_item: {
    label: '订单明细',
    fields: {
      id: { type: T.INT, pk: true },
      order_id: { type: T.INT, required: true, ref: 'order' },
      dish_id: { type: T.INT, ref: 'dish' },
      dish_name: { type: T.TEXT, required: true, max: 60 },
      category_id: { type: T.INT },
      category_name: { type: T.TEXT, max: 30 },
      price_cent: { type: T.MONEY, required: true, min: 0 },
      qty: { type: T.INT, required: true, min: 1, default: 1 },
      amount_cent: { type: T.MONEY, required: true, min: 0 },
      remark: { type: T.TEXT, max: 200 },
      print_kitchen: { type: T.BOOL, default: 1 },
      kitchen_printer_id: { type: T.INT },
      printed_qty: { type: T.INT, default: 0, min: 0 },
      // ── 变更留痕（迁移 002）──
      change_type: { type: T.ENUM(['NORMAL', 'ADD', 'VOID']), default: 'NORMAL' },
      change_qty: { type: T.INT, default: 0, min: 0 },
      seq: { type: T.INT, default: 0 },
      is_custom: { type: T.BOOL, default: 0 },
      ref_item_id: { type: T.INT },
      change_printed: { type: T.BOOL, default: 0 },
      printed_ticket_id: { type: T.INT },
      /** 加菜单是否已打给顾客（迁移 005；与厨房单的 printed_ticket_id 是两条流程） */
      slip_printed: { type: T.BOOL, default: 0 },
      changed_by: { type: T.INT },
      changed_at: { type: T.TEXT, readonly: true },
      created_at: { type: T.TEXT, readonly: true }
    }
  },

  print_ticket: {
    label: '厨房工单',
    unique: [['ticket_no']],
    fields: {
      id: { type: T.INT, pk: true },
      order_id: { type: T.INT, required: true, ref: 'order' },
      ticket_no: { type: T.TEXT, required: true, max: 40, readonly: true },
      ticket_type: { type: T.ENUM(['NORMAL', 'ADD', 'VOID']), required: true },
      printer_id: { type: T.INT },
      printer_name: { type: T.TEXT, max: 200 },
      paper_cols: { type: T.INT },
      item_count: { type: T.INT, default: 0 },
      items_json: { type: T.TEXT },
      content: { type: T.TEXT },
      print_mode: { type: T.ENUM(['AUTO', 'MANUAL', 'REPRINT']), default: 'AUTO' },
      status: { type: T.ENUM(['PENDING', 'SUCCESS', 'FAIL']), default: 'PENDING' },
      err_msg: { type: T.TEXT },
      operator_id: { type: T.INT },
      created_at: { type: T.TEXT, readonly: true }
    }
  },

  pay_transaction: {
    label: '支付流水',
    fields: {
      id: { type: T.INT, pk: true },
      order_id: { type: T.INT, required: true, ref: 'order' },
      pay_no: { type: T.TEXT, required: true, max: 40 },
      method: { type: T.ENUM(['CASH', 'WX_MICROPAY', 'WX_STATIC_MANUAL']), required: true },
      amount_cent: { type: T.MONEY, required: true, min: 0 },
      status: { type: T.ENUM(['INIT', 'WAITING', 'SUCCESS', 'FAIL', 'TIMEOUT', 'REVERSED']), default: 'INIT' },
      out_trade_no: { type: T.TEXT, max: 32 },
      transaction_id: { type: T.TEXT, max: 40 },
      trade_type: { type: T.TEXT, max: 16 },
      code_url: { type: T.TEXT },
      trade_state: { type: T.TEXT, max: 16 },
      err_code: { type: T.TEXT, max: 40 },
      err_code_des: { type: T.TEXT, max: 200 },
      auth_code_tail: { type: T.TEXT, max: 8 },
      operator_id: { type: T.INT },
      confirmed_by: { type: T.INT },
      created_at: { type: T.TEXT, readonly: true },
      finished_at: { type: T.TEXT, readonly: true },
      updated_at: { type: T.TEXT, readonly: true }
    }
  },

  pay_log: {
    label: '支付请求日志',
    fields: {
      id: { type: T.INT, pk: true },
      transaction_id: { type: T.INT },
      out_trade_no: { type: T.TEXT, max: 32 },
      api: { type: T.TEXT, required: true, max: 20 },
      request_xml: { type: T.TEXT },
      response_xml: { type: T.TEXT },
      http_status: { type: T.INT },
      cost_ms: { type: T.INT },
      ok: { type: T.BOOL },
      err_code: { type: T.TEXT, max: 40 },
      created_at: { type: T.TEXT, readonly: true }
    }
  },

  print_log: {
    label: '打印日志',
    fields: {
      id: { type: T.INT, pk: true },
      order_id: { type: T.INT, required: true },
      job_type: { type: T.ENUM(['receipt', 'kitchen']), required: true },
      printer_id: { type: T.INT },
      printer_name: { type: T.TEXT, max: 200 },
      paper_cols: { type: T.INT },
      item_count: { type: T.INT },
      status: { type: T.ENUM(['SUCCESS', 'FAIL']), required: true },
      err_msg: { type: T.TEXT },
      operator_id: { type: T.INT },
      created_at: { type: T.TEXT, readonly: true }
    }
  },

  setting: {
    label: '系统设置',
    unique: [['key']],
    fields: {
      key: { type: T.TEXT, pk: true, required: true, max: 60 },
      value: { type: T.TEXT },
      updated_at: { type: T.TEXT, readonly: true }
    }
  }
}

/** 字段类型 → 允许过滤/排序的操作符 */
export const FILTER_OPS = {
  eq: '=',
  ne: '!=',
  gt: '>',
  gte: '>=',
  lt: '<',
  lte: '<=',
  like: 'LIKE',
  in: 'IN'
}

export function getTable(name) {
  const t = TABLES[name]
  if (!t) throw new Error(`未登记的表: ${name}`)
  return t
}

/**
 * 领域查询封装：把散落在业务里的 SQL 收在这里，Store 只负责通用 CRUD。
 */

import { formatDate, formatDateTime, normalizeDateRange } from '../util/time.js'
import { tableSortKey } from '../util/order-input.js'
import { decorateItems, groupItems, sortKeyFor, CHANGE_TYPE } from '../util/order-items.js'
import { notFound, badRequest } from '../util/errors.js'

export function createRepositories({ store, db, logger }) {
  const tx = (fn) => db.tx(fn)

  const categories = {
    listAll({ onlyEnabled = false } = {}) {
      const where = onlyEnabled ? 'WHERE is_enabled = 1' : ''
      return db.all(`SELECT * FROM category ${where} ORDER BY sort_no ASC, id ASC`)
    },
    /** 分类 + 菜品数量 */
    listWithCount() {
      return db.all(
        `SELECT c.*, (SELECT COUNT(*) FROM dish d WHERE d.category_id = c.id) AS dish_count
         FROM category c ORDER BY c.sort_no ASC, c.id ASC`
      )
    },
    removeCascade(id) {
      return tx(() => {
        const used = Number(db.scalar('SELECT COUNT(*) FROM dish WHERE category_id = ?', [id]) || 0)
        if (used > 0) throw badRequest(`该分类下还有 ${used} 个菜品，请先移除或改分类`)
        db.run('DELETE FROM category_printer WHERE category_id = ?', [id])
        const res = db.run('DELETE FROM category WHERE id = ?', [id])
        if (!res.changes) throw notFound('分类不存在')
        return { id, changes: res.changes }
      })
    }
  }

  const dishes = {
    /** 菜单页：分类 + 菜品（含厨房打印配置） */
    listByCategory(categoryId, { onlyEnabled = false } = {}) {
      const parts = []
      const params = []
      if (categoryId) {
        parts.push('d.category_id = ?')
        params.push(categoryId)
      }
      if (onlyEnabled) parts.push('d.is_enabled = 1')
      const where = parts.length ? `WHERE ${parts.join(' AND ')}` : ''
      return db.all(
        `SELECT d.*, c.name AS category_name, p.name AS kitchen_printer_name
         FROM dish d
         LEFT JOIN category c ON c.id = d.category_id
         LEFT JOIN printer  p ON p.id = d.kitchen_printer_id
         ${where}
         ORDER BY c.sort_no ASC, d.sort_no ASC, d.id ASC`,
        params
      )
    },

    /** 扫码枪/助记码查菜：code 或 name 前缀匹配 */
    lookupByCode(code) {
      const v = String(code || '').trim()
      if (!v) return null
      return db.get(
        `SELECT d.*, c.name AS category_name FROM dish d
         LEFT JOIN category c ON c.id = d.category_id
         WHERE d.is_enabled = 1 AND (d.code = ? OR d.name = ?)
         LIMIT 1`,
        [v, v]
      )
    },

    /** 厨房打印目标解析：菜品指定 → 分类兜底 → 全局默认厨房机 */
    resolveKitchenPrinters(dishRow) {
      const targets = []
      if (dishRow?.kitchen_printer_id) {
        const p = db.get('SELECT * FROM printer WHERE id = ? AND is_enabled = 1', [dishRow.kitchen_printer_id])
        if (p) targets.push(p)
      }
      if (!targets.length && dishRow?.category_id) {
        const rows = db.all(
          `SELECT p.* FROM category_printer cp
           JOIN printer p ON p.id = cp.printer_id
           WHERE cp.category_id = ? AND p.is_enabled = 1
           ORDER BY p.id`,
          [dishRow.category_id]
        )
        targets.push(...rows)
      }
      if (!targets.length) {
        const def = db.get(
          "SELECT * FROM printer WHERE usage = 'kitchen' AND is_default = 1 AND is_enabled = 1 LIMIT 1"
        )
        if (def) targets.push(def)
      }
      if (!targets.length) {
        const anyKitchen = db.get("SELECT * FROM printer WHERE usage = 'kitchen' AND is_enabled = 1 LIMIT 1")
        if (anyKitchen) targets.push(anyKitchen)
      }
      // 去重
      const seen = new Set()
      return targets.filter((p) => (seen.has(p.id) ? false : (seen.add(p.id), true)))
    },

    remove(id) {
      const used = Number(db.scalar('SELECT COUNT(*) FROM order_item WHERE dish_id = ?', [id]) || 0)
      if (used > 0) {
        // 历史订单里的菜品名称是快照，可安全删除，但要提示使用者
        logger?.warn(`菜品 ${id} 已被 ${used} 条历史明细引用，删除后历史小票仍保留名称快照`)
      }
      return store.remove('dish', id)
    }
  }

  const printers = {
    listAll() {
      return db.all(`SELECT * FROM printer ORDER BY usage ASC, is_default DESC, id ASC`)
    },
    listByUsage(usage) {
      return db.all(
        `SELECT * FROM printer WHERE usage = ? AND is_enabled = 1 ORDER BY is_default DESC, id ASC`,
        [usage]
      )
    },
    defaultReceipt() {
      return db.get(
        "SELECT * FROM printer WHERE usage = 'receipt' AND is_enabled = 1 ORDER BY is_default DESC, id ASC LIMIT 1"
      )
    },
    /** 同一用途下仅允许一台默认机 */
    clearDefault(usage, exceptId = null) {
      if (exceptId) {
        db.run('UPDATE printer SET is_default = 0 WHERE usage = ? AND id <> ?', [usage, exceptId])
      } else {
        db.run('UPDATE printer SET is_default = 0 WHERE usage = ?', [usage])
      }
    },
    save(payload) {
      return tx(() => {
        const result = store.save('printer', payload)
        if (result.data?.is_default) this.clearDefault(result.data.usage, result.id)
        return result
      })
    },
    remove(id) {
      return tx(() => {
        db.run('UPDATE dish SET kitchen_printer_id = NULL WHERE kitchen_printer_id = ?', [id])
        db.run('DELETE FROM category_printer WHERE printer_id = ?', [id])
        return store.remove('printer', id)
      })
    },
    categoryMap() {
      return db.all(
        `SELECT cp.category_id, cp.printer_id, c.name AS category_name, p.name AS printer_name
         FROM category_printer cp
         LEFT JOIN category c ON c.id = cp.category_id
         LEFT JOIN printer  p ON p.id = cp.printer_id
         ORDER BY cp.category_id`
      )
    },
    saveCategoryMap(categoryId, printerIds = []) {
      return tx(() => {
        db.run('DELETE FROM category_printer WHERE category_id = ?', [categoryId])
        for (const pid of printerIds) {
          db.run('INSERT OR IGNORE INTO category_printer (category_id, printer_id) VALUES (?, ?)', [
            categoryId,
            pid
          ])
        }
        return { category_id: categoryId, printer_ids: printerIds }
      })
    }
  }

  const operators = {
    listAll() {
      return db.all(
        `SELECT id, name, role, is_enabled, last_login_at, created_at,
                CASE WHEN pwd_hash IS NULL OR pwd_hash = '' THEN 0 ELSE 1 END AS has_password
         FROM operator ORDER BY role DESC, id ASC`
      )
    },
    byName(name) {
      return db.get('SELECT * FROM operator WHERE name = ?', [name])
    },
    touchLogin(id) {
      db.run('UPDATE operator SET last_login_at = ? WHERE id = ?', [formatDateTime(), id])
    },
    remove(id) {
      return tx(() => {
        const refs = Number(
          db.scalar(
            'SELECT (SELECT COUNT(*) FROM "order" WHERE operator_id = ? OR confirmed_by = ?) + ' +
              '(SELECT COUNT(*) FROM pay_transaction WHERE operator_id = ? OR confirmed_by = ?)',
            [id, id, id, id]
          ) || 0
        )
        if (refs > 0) throw badRequest('该操作员已有关联订单/收款记录，建议改为停用')
        return store.remove('operator', id)
      })
    }
  }

  const orders = {
    /** 列表：按日期区间/状态/关键字查询，带明细条数 */
    list({ dateFrom, dateTo, status, keyword, limit = 200, offset = 0 } = {}) {
      const { start, end } = normalizeDateRange(dateFrom || formatDate(), dateTo)
      const parts = []
      const params = []
      if (start) {
        parts.push('o.created_at >= ?')
        params.push(start)
      }
      if (end) {
        parts.push('o.created_at <= ?')
        params.push(end)
      }
      if (status && status !== 'ALL') {
        if (Array.isArray(status)) {
          parts.push(`o.status IN (${status.map(() => '?').join(', ')})`)
          params.push(...status)
        } else {
          parts.push('o.status = ?')
          params.push(status)
        }
      }
      if (keyword) {
        parts.push('(o.order_no LIKE ? OR IFNULL(o.table_no, \'\') LIKE ?)')
        params.push(`%${keyword}%`, `%${keyword}%`)
      }
      const where = parts.length ? `WHERE ${parts.join(' AND ')}` : ''
      const rows = db.all(
        `SELECT o.*, op.name AS operator_name, cb.name AS confirmed_by_name,
                (SELECT COUNT(*) FROM order_item i WHERE i.order_id = o.id) AS item_count,
                (SELECT IFNULL(SUM(i.qty), 0) FROM order_item i WHERE i.order_id = o.id) AS qty_total
         FROM "order" o
         LEFT JOIN operator op ON op.id = o.operator_id
         LEFT JOIN operator cb ON cb.id = o.confirmed_by
         ${where}
         ORDER BY o.id DESC
         LIMIT ? OFFSET ?`,
        [...params, limit, offset]
      )
      // 统计口径是**整个筛选范围**，不是当前页 ——
      // 否则翻到第 2 页，金额就变成"第 2 页的金额"，对账时会被误导。
      const summary = db.get(
        `SELECT COUNT(*) AS order_count,
                IFNULL(SUM(CASE WHEN o.status IN ('PAID','MAKING','DONE') THEN o.paid_cent ELSE 0 END), 0) AS paid_cent,
                IFNULL(SUM(o.total_cent), 0) AS total_cent,
                IFNULL(SUM(CASE WHEN o.status = 'PENDING' THEN 1 ELSE 0 END), 0) AS pending_count,
                IFNULL(SUM(CASE WHEN o.status = 'CANCELLED' THEN 1 ELSE 0 END), 0) AS cancelled_count
         FROM "order" o ${where}`,
        params
      )
      return { rows, total: Number(summary?.order_count || 0), summary, limit, offset }
    },

    detail(id) {
      const order = db.get(
        `SELECT o.*, op.name AS operator_name, cb.name AS confirmed_by_name
         FROM "order" o
         LEFT JOIN operator op ON op.id = o.operator_id
         LEFT JOIN operator cb ON cb.id = o.confirmed_by
         WHERE o.id = ?`,
        [id]
      )
      if (!order) throw notFound('订单不存在')
      const rawItems = db.all('SELECT * FROM order_item WHERE order_id = ? ORDER BY id ASC', [id])
      const { items, summary } = decorateItems(rawItems)
      items.sort((a, b) => sortKeyFor(a) - sortKeyFor(b))
      const payments = db.all('SELECT * FROM pay_transaction WHERE order_id = ? ORDER BY id ASC', [id])
      const prints = db.all('SELECT * FROM print_log WHERE order_id = ? ORDER BY id DESC LIMIT 50', [id])
      return { order, items, groups: groupItems(items), summary, payments, prints }
    },

    /**
     * 待支付订单列表（点单取单 / 收银台共用）。
     * 每行带上菜品摘要，收银员不必逐单点开就能核对。
     */
    listOpen({ tableNo, limit = 200 } = {}) {
      const parts = ["o.status = 'PENDING'"]
      const params = []
      if (tableNo) {
        parts.push('o.table_no = ?')
        params.push(String(tableNo))
      }
      const rows = db.all(
        `SELECT o.*, op.name AS operator_name
         FROM "order" o
         LEFT JOIN operator op ON op.id = o.operator_id
         WHERE ${parts.join(' AND ')}
         ORDER BY o.id ASC
         LIMIT ?`,
        [...params, limit]
      )

      // 摘要与金额一律按"有效数量"计算：退掉的菜不计，
      // 否则收银台会看到与实际应收不一致的金额。
      const itemRows = rows.length
        ? db.all(
            `SELECT * FROM order_item WHERE order_id IN (${rows.map(() => '?').join(', ')}) ORDER BY id ASC`,
            rows.map((r) => r.id)
          )
        : []
      const byOrder = new Map()
      for (const it of itemRows) {
        if (!byOrder.has(it.order_id)) byOrder.set(it.order_id, [])
        byOrder.get(it.order_id).push(it)
      }
      for (const row of rows) {
        const { items, summary } = decorateItems(byOrder.get(row.id) || [])
        row.qty_total = summary.qty_total
        row.item_count = items.filter((i) => i.change_type !== CHANGE_TYPE.VOID).length
        row.total_cent = summary.total_cent
        row.add_count = summary.add_count
        row.void_count = summary.void_count
        row.items_summary = items
          .filter((i) => i.change_type !== CHANGE_TYPE.VOID && i.effective_qty > 0)
          .map((i) => `${i.dish_name}×${i.effective_qty}`)
          .join('、')
      }

      // 桌号是数字文本，用纯函数排序：数字升序、打包（空桌号）排最后，
      // 不依赖 SQL 的 CAST 行为，排序规则可单测。
      rows.sort((a, b) => tableSortKey(a.table_no) - tableSortKey(b.table_no) || a.id - b.id)
      const total = Number(
        db.scalar(`SELECT COUNT(*) AS c FROM "order" o WHERE ${parts.join(' AND ')}`, params) || 0
      )
      return { rows, total }
    },

    /** 未支付订单（用于静态码出码/付款码收款校验） */
    openOrder(id) {
      const order = db.get('SELECT * FROM "order" WHERE id = ?', [id])
      if (!order) throw notFound('订单不存在')
      if (order.status !== 'PENDING') {
        throw badRequest(`订单当前状态为「${order.status}」，不能发起收款`)
      }
      return order
    },

    /** 当日营业汇总 */
    dailySummary(date = formatDate()) {
      const { from, to } = { from: `${date} 00:00:00`, to: `${date} 23:59:59` }
      const totals = db.get(
        `SELECT
           COUNT(*) AS order_count,
           IFNULL(SUM(CASE WHEN status IN ('PAID','MAKING','DONE') THEN 1 ELSE 0 END), 0) AS paid_count,
           IFNULL(SUM(CASE WHEN status IN ('PAID','MAKING','DONE') THEN paid_cent ELSE 0 END), 0) AS paid_amount,
           IFNULL(SUM(CASE WHEN status = 'DONE' THEN 1 ELSE 0 END), 0) AS done_count,
           IFNULL(SUM(CASE WHEN status = 'CANCELLED' THEN 1 ELSE 0 END), 0) AS cancelled_count,
           IFNULL(SUM(CASE WHEN status = 'PENDING' THEN 1 ELSE 0 END), 0) AS pending_count
         FROM "order" WHERE created_at >= ? AND created_at <= ?`,
        [from, to]
      )
      const byMethod = db.all(
        `SELECT IFNULL(pay_method, 'UNKNOWN') AS pay_method, COUNT(*) AS cnt, IFNULL(SUM(paid_cent),0) AS amount
         FROM "order"
         WHERE created_at >= ? AND created_at <= ? AND status IN ('PAID','MAKING','DONE')
         GROUP BY IFNULL(pay_method, 'UNKNOWN')`,
        [from, to]
      )
      return { date, totals, byMethod }
    }
  }

  const printJobs = {
    record(entry) {
      return store.insert('print_log', { ...entry, created_at: formatDateTime() })
    },
    listByOrder(orderId) {
      return db.all('SELECT * FROM print_log WHERE order_id = ? ORDER BY id DESC', [orderId])
    },
    recent(limit = 100) {
      return db.all(
        `SELECT pl.*, o.order_no FROM print_log pl
         LEFT JOIN "order" o ON o.id = pl.order_id
         ORDER BY pl.id DESC LIMIT ?`,
        [limit]
      )
    }
  }

  /** 厨房工单（补打与"有单没打出去"提醒都基于它） */
  const tickets = {
    listByOrder(orderId, limit = 100) {
      return db.all(
        `SELECT * FROM print_ticket WHERE order_id = ? ORDER BY id DESC LIMIT ?`,
        [orderId, limit]
      )
    },
    getById(id) {
      return db.get('SELECT * FROM print_ticket WHERE id = ?', [id])
    },
    recent(limit = 100) {
      return db.all(
        `SELECT pt.*, o.order_no FROM print_ticket pt
         LEFT JOIN "order" o ON o.id = pt.order_id
         ORDER BY pt.id DESC LIMIT ?`,
        [limit]
      )
    },
    /** 未成功打出的工单数（界面红点提醒） */
    countFailed(orderId) {
      return Number(
        db.scalar("SELECT COUNT(*) AS c FROM print_ticket WHERE order_id = ? AND status <> 'SUCCESS'", [
          orderId
        ]) || 0
      )
    }
  }

  const payLogs = {
    record(entry) {
      return store.insert('pay_log', { ...entry, created_at: formatDateTime() })
    },
    listByOutTradeNo(outTradeNo, limit = 50) {
      return db.all('SELECT * FROM pay_log WHERE out_trade_no = ? ORDER BY id DESC LIMIT ?', [
        outTradeNo,
        limit
      ])
    },
    recent(limit = 100) {
      return db.all('SELECT * FROM pay_log ORDER BY id DESC LIMIT ?', [limit])
    }
  }

  return { categories, dishes, printers, operators, orders, printJobs, payLogs, tickets }
}

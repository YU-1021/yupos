/**
 * 通用数据仓储。
 *
 * 面试点：为什么不用 ORM？——本项目表结构稳定、查询简单，
 * 一个表驱动的通用仓储 + 显式 SQL 既省样板又便于排查，
 * 同时避免引入 better-sqlite3/ORM 的打包与原生编译负担。
 *
 * 所有写操作都经过字段白名单校验，杜绝渲染进程传入未登记字段或 SQL 片段。
 */

import { getTable, FILTER_OPS } from './schema.js'
import { AppError, badRequest, dbError, notFound } from '../util/errors.js'
import { ERROR_CODES } from '@shared/ipc-contract.mjs'
import { formatDateTime } from '../util/time.js'

/** 唯一约束 → 面向收银员的中文提示 */
const UNIQUE_HINTS = {
  category: '分类名称已存在',
  dish: '同一分类下已有同名菜品',
  printer: '该打印机已配置过相同用途',
  operator: '操作员名称已存在',
  setting: '配置项已存在'
}

export class Store {
  constructor({ db, logger }) {
    this.db = db
    this.logger = logger
  }

  // ───────────────────────── 校验与转换 ─────────────────────────

  _coerce(table, field, def, value) {
    if (value === null || value === undefined || value === '') {
      if (def.required) throw badRequest(`${table}.${field} 不能为空`)
      return def.type === 'bool' ? (def.default ?? 0) : (def.default ?? null)
    }

    switch (def.type) {
      case 'int':
      case 'money': {
        const n = Number(value)
        if (!Number.isFinite(n)) throw badRequest(`${table}.${field} 必须是数字`)
        const int = Math.round(n)
        if (def.min !== undefined && int < def.min) throw badRequest(`${table}.${field} 不能小于 ${def.min}`)
        if (def.max !== undefined && int > def.max) throw badRequest(`${table}.${field} 不能大于 ${def.max}`)
        return int
      }
      case 'bool':
        return value === true || value === 1 || value === '1' || value === 'true' ? 1 : 0
      case 'enum': {
        const v = String(value)
        if (!def.values.includes(v)) {
          throw badRequest(`${table}.${field} 取值必须是 ${def.values.join(' / ')} 之一`)
        }
        return v
      }
      default: {
        const v = String(value)
        if (def.max && v.length > def.max) throw badRequest(`${table}.${field} 长度不能超过 ${def.max}`)
        return v
      }
    }
  }

  /**
   * 过滤 payload：只保留已登记字段。
   * 注意这里**不做** readonly 过滤与默认值填充：
   *   - readonly 字段（如 order_no、created_at）由 Store 内部在写入时补齐，
   *     但仍需走必填/类型校验，否则"外部不可传"就变成了"谁都写不进去"；
   *   - 默认值只在新增时补，更新时不应把未传字段重置为默认值。
   */
  filterFields(table, payload = {}) {
    const meta = getTable(table)
    const out = {}
    const unknown = []
    for (const [key, value] of Object.entries(payload)) {
      const def = meta.fields[key]
      if (!def) {
        unknown.push(key)
        continue
      }
      if (def.pk) continue
      out[key] = value
    }
    if (unknown.length) this.logger?.warn(`忽略未登记字段 [${table}]: ${unknown.join(', ')}`)
    return out
  }

  /** 组装待写入数据：过滤 → 校验类型 → 回填时间戳 */
  prepareData(table, payload, { forInsert = false } = {}) {
    const meta = getTable(table)
    const raw = this.filterFields(table, payload)
    const data = {}
    for (const [key, value] of Object.entries(raw)) {
      const def = meta.fields[key]
      if (forInsert && def.readonly) {
        // 只读字段允许内部首次写入（order_no / created_at），空值则跳过留待校验
        if (value === undefined || value === null || value === '') continue
      } else if (def.readonly) {
        continue
      }
      data[key] = this._coerce(table, key, def, value)
    }

    if (forInsert) {
      for (const [key, def] of Object.entries(meta.fields)) {
        if (def.pk || def.readonly || def.required) continue
        if (data[key] === undefined && def.default !== undefined) data[key] = def.default
      }
      if (meta.fields.created_at && data.created_at === undefined) data.created_at = formatDateTime()
    }
    if (meta.fields.updated_at) data.updated_at = formatDateTime()
    return data
  }

  /** 兼容旧调用名 */
  sanitizeInput(table, payload = {}) {
    return this.prepareData(table, payload, { forInsert: true })
  }

  _wrapDbError(table, err) {
    // Db 层可能已把驱动错误包装成 AppError(DB_ERROR)，原始信息保留在 detail/cause
    const msg = `${err?.message || ''} ${err?.detail || ''} ${err?.cause?.message || ''}`
    if (/UNIQUE constraint failed/i.test(msg)) {
      return new AppError(ERROR_CODES.CONFLICT, UNIQUE_HINTS[table] || '数据已存在，不能重复', {
        detail: msg.trim()
      })
    }
    if (/FOREIGN KEY constraint failed/i.test(msg)) {
      return badRequest('关联数据不存在或已被引用，无法完成操作')
    }
    if (/CHECK constraint failed/i.test(msg)) {
      return badRequest('数据不满足约束条件')
    }
    if (err instanceof AppError) return err
    return dbError('数据库操作失败', msg.trim())
  }

  // ───────────────────────── 通用 CRUD ─────────────────────────

  getById(table, id) {
    return this.db.get(`SELECT * FROM "${table}" WHERE id = ?`, [id])
  }

  getBy(table, where) {
    const { clause, params } = this._buildWhere(where)
    return this.db.get(`SELECT * FROM "${table}" ${clause} LIMIT 1`, params)
  }

  list(table, query = {}) {
    const { clause, params } = this._buildWhere(query.filter)
    const orderBy = this._buildOrderBy(query.sortBy, query.order, table)
    const limit = clampInt(query.limit, 1, 1000, 200)
    const offset = clampInt(query.offset, 0, 1_000_000, 0)
    const rows = this.db.all(
      `SELECT * FROM "${table}" ${clause} ${orderBy} LIMIT ? OFFSET ?`,
      [...params, limit, offset]
    )
    const total = query.withTotal === false ? null : this.count(table, query.filter)
    return { rows, total, limit, offset }
  }

  count(table, filter) {
    const { clause, params } = this._buildWhere(filter)
    return Number(this.db.scalar(`SELECT COUNT(*) AS c FROM "${table}" ${clause}`, params) || 0)
  }

  insert(table, payload) {
    const data = this.prepareData(table, payload, { forInsert: true })
    const meta = getTable(table)
    // 校验必填
    for (const [key, def] of Object.entries(meta.fields)) {
      if (def.required && !def.pk && (data[key] === undefined || data[key] === null)) {
        throw badRequest(`${meta.label} 缺少必填项：${key}`)
      }
    }

    const keys = Object.keys(data)
    if (!keys.length) throw badRequest('没有可写入的字段')
    const sql = `INSERT INTO "${table}" (${keys.map((k) => `"${k}"`).join(', ')}) VALUES (${keys.map(() => '?').join(', ')})`
    try {
      const res = this.db.run(sql, keys.map((k) => data[k]))
      return { id: res.lastInsertRowid, changes: res.changes, data }
    } catch (err) {
      throw this._wrapDbError(table, err)
    }
  }

  update(table, id, payload) {
    const meta = getTable(table)
    if (!this.getById(table, id)) throw notFound(`${meta.label}不存在`)
    const data = this.prepareData(table, payload, { forInsert: false })
    const keys = Object.keys(data)
    if (!keys.length) return { id, changes: 0 }
    const sql = `UPDATE "${table}" SET ${keys.map((k) => `"${k}" = ?`).join(', ')} WHERE id = ?`
    try {
      const res = this.db.run(sql, [...keys.map((k) => data[k]), id])
      return { id, changes: res.changes, data }
    } catch (err) {
      throw this._wrapDbError(table, err)
    }
  }

  /** 新增或更新：payload 带 id 则更新 */
  save(table, payload) {
    const id = payload?.id
    if (id === undefined || id === null || id === '') return this.insert(table, payload)
    return { ...this.update(table, Number(id), payload), id: Number(id) }
  }

  remove(table, id) {
    const meta = getTable(table)
    try {
      const res = this.db.run(`DELETE FROM "${table}" WHERE id = ?`, [id])
      if (!res.changes) throw notFound(`${meta.label}不存在`)
      return { id: Number(id), changes: res.changes }
    } catch (err) {
      throw this._wrapDbError(table, err)
    }
  }

  // ───────────────────────── 条件构造 ─────────────────────────

  /**
   * filter 形如：
   *   { status: 'PENDING', name: { like: '鱼' }, total_cent: { gte: 1000 }, id: { in: [1,2] } }
   * 也支持两个参数形式：list(table, { status:'PENDING' }) 直接当 filter 用。
   */
  _buildWhere(filter) {
    if (!filter) return { clause: '', params: [] }
    const parts = []
    const params = []
    for (const [key, raw] of Object.entries(filter)) {
      if (raw === undefined) continue
      if (raw === null) {
        parts.push(`"${key}" IS NULL`)
        continue
      }
      if (typeof raw === 'object' && !Array.isArray(raw)) {
        for (const [op, value] of Object.entries(raw)) {
          const sqlOp = FILTER_OPS[op]
          if (!sqlOp) throw badRequest(`不支持的过滤操作符: ${op}`)
          if (value === null || value === undefined) continue
          if (op === 'in') {
            const arr = Array.isArray(value) ? value : [value]
            if (!arr.length) {
              parts.push('1 = 0')
              continue
            }
            parts.push(`"${key}" IN (${arr.map(() => '?').join(', ')})`)
            params.push(...arr)
          } else if (op === 'like') {
            parts.push(`"${key}" LIKE ?`)
            params.push(`%${value}%`)
          } else {
            parts.push(`"${key}" ${sqlOp} ?`)
            params.push(value)
          }
        }
        continue
      }
      parts.push(`"${key}" = ?`)
      params.push(raw)
    }
    return { clause: parts.length ? `WHERE ${parts.join(' AND ')}` : '', params }
  }

  _buildOrderBy(sortBy, order, table) {
    const meta = getTable(table)
    const dir = String(order || 'desc').toLowerCase() === 'asc' ? 'ASC' : 'DESC'
    if (sortBy && meta.fields[sortBy]) {
      // 排序字段有二级兜底，保证分页稳定
      const fallback = meta.fields.id ? ', id DESC' : ''
      return `ORDER BY "${sortBy}" ${dir}${fallback}`
    }
    if (meta.fields.sort_no && meta.fields.created_at) return 'ORDER BY sort_no ASC, id ASC'
    if (meta.fields.id) return `ORDER BY id ${dir}`
    return ''
  }

  // ───────────────────────── 业务辅助 ─────────────────────────

  /**
   * 取当日订单流水号（规则：前缀 + yyyyMMdd-XXXX）。
   * 在事务内自增，保证并发下不重复。
   */
  nextOrderNo({ prefix = 'Y', date }) {
    const bizDate = String(date || '').replace(/-/g, '')
    return this.db.tx(() => {
      this.db.run('INSERT OR IGNORE INTO order_seq (biz_date, seq) VALUES (?, 0)', [bizDate])
      this.db.run('UPDATE order_seq SET seq = seq + 1 WHERE biz_date = ?', [bizDate])
      const seq = Number(this.db.scalar('SELECT seq FROM order_seq WHERE biz_date = ?', [bizDate]) || 1)
      return `${prefix}${bizDate}-${String(seq).padStart(4, '0')}`
    })
  }

  /** 生成支付流水号 */
  nextPayNo(dateCompact) {
    return `P${dateCompact}${Math.random().toString(36).slice(2, 8).toUpperCase()}`
  }

  // ───────────────────────── 设置项 ─────────────────────────

  getSetting(key, fallback = null) {
    const row = this.db.get('SELECT value FROM setting WHERE key = ?', [key])
    if (!row) return fallback
    return row.value
  }

  getSettingJson(key, fallback = null) {
    const raw = this.getSetting(key)
    if (raw === null || raw === undefined || raw === '') return fallback
    try {
      return JSON.parse(raw)
    } catch {
      return fallback
    }
  }

  setSetting(key, value) {
    const text = typeof value === 'string' ? value : JSON.stringify(value)
    this.db.run(
      `INSERT INTO setting (key, value, updated_at) VALUES (?, ?, ?)
       ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at`,
      [key, text, formatDateTime()]
    )
    return { key, value: text }
  }

  allSettings() {
    const rows = this.db.all('SELECT key, value FROM setting ORDER BY key')
    const out = {}
    for (const r of rows) {
      try {
        out[r.key] = JSON.parse(r.value)
      } catch {
        out[r.key] = r.value
      }
    }
    return out
  }

  deleteSetting(key) {
    return this.db.run('DELETE FROM setting WHERE key = ?', [key]).changes
  }

  /** 删除指定前缀的设置项，返回删除条数 */
  deleteSettingsByPrefix(prefix) {
    const rows = this.db.all('SELECT key FROM setting WHERE key LIKE ?', [`${prefix}%`])
    for (const row of rows) this.db.run('DELETE FROM setting WHERE key = ?', [row.key])
    return rows.length
  }

  /** 首页自检：各项资料的条数 */
  summary() {
    const one = (sql) => Number(this.db.scalar(sql) || 0)
    return {
      categories: one('SELECT COUNT(*) FROM category'),
      dishes: one('SELECT COUNT(*) FROM dish'),
      printers: one('SELECT COUNT(*) FROM printer'),
      operators: one('SELECT COUNT(*) FROM operator'),
      orders: one('SELECT COUNT(*) FROM "order"'),
      pendingOrders: one("SELECT COUNT(*) FROM \"order\" WHERE status = 'PENDING'")
    }
  }
}

function clampInt(value, min, max, fallback) {
  const n = Number(value)
  if (!Number.isFinite(n)) return fallback
  return Math.min(max, Math.max(min, Math.trunc(n)))
}

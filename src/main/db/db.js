/**
 * 数据库连接封装。
 *
 * 驱动选择：优先使用 Node 内置的 node:sqlite（Electron 内置 Node ≥22.5 即可用），
 * 避免 better-sqlite3/sqlite3 的原生编译与 electron-rebuild 环节。
 * 若运行时不支持，抛出的错误会明确指出该问题，便于快速决策降级方案。
 */

import fs from 'node:fs'
import path from 'node:path'
import { dbError } from '../util/errors.js'

const SQLITE_HINT =
  '当前运行时不支持 node:sqlite。请在 electron.vite.config.mjs 中关闭主进程打包 ' +
  '(build.rollupOptions…或改用 externalizeDepsPlugin 排除) 并使用 Electron 内置 Node ≥ 22.5，' +
  '或降级为 better-sqlite3 + electron-rebuild。'

export class Db {
  /**
   * @param {{ file: string, logger?: object, verbose?: boolean }} opts
   */
  constructor(opts = {}) {
    this.file = opts.file
    this.logger = opts.logger
    this.verbose = opts.verbose ?? false
    this.raw = null
    this.driver = null
    this._txDepth = 0
  }

  async loadDriver() {
    if (this.raw) return this.raw
    try {
      const mod = await import('node:sqlite')
      this.driver = 'node:sqlite'
      this.DatabaseSync = mod.DatabaseSync
      return null
    } catch (err) {
      throw dbError(SQLITE_HINT, err?.message)
    }
  }

  async open() {
    await this.loadDriver()
    if (this.raw) return this
    if (this.file !== ':memory:') {
      fs.mkdirSync(path.dirname(this.file), { recursive: true })
    }
    try {
      this.raw = new this.DatabaseSync(this.file)
    } catch (err) {
      throw dbError(`打开数据库失败: ${this.file}`, err?.message)
    }
    this._applyPragmas()
    this.logger?.info(`数据库已打开 (${this.driver}): ${this.file}`)
    return this
  }

  _applyPragmas() {
    const pragmas = [
      'PRAGMA journal_mode = WAL',
      'PRAGMA synchronous = NORMAL',
      'PRAGMA foreign_keys = ON',
      'PRAGMA busy_timeout = 5000',
      'PRAGMA temp_store = MEMORY'
    ]
    for (const sql of pragmas) {
      try {
        this.raw.exec(sql)
      } catch (err) {
        this.logger?.warn(`PRAGMA 执行失败: ${sql}`, err?.message)
      }
    }
  }

  /** 无参数 DDL/脚本 */
  exec(sql) {
    try {
      return this.raw.exec(sql)
    } catch (err) {
      this.logger?.error('SQL 执行失败:', sql.slice(0, 200), err?.message)
      throw dbError('数据库执行失败', err?.message)
    }
  }

  /** @returns {Array<object>} */
  all(sql, params = []) {
    try {
      return this.raw.prepare(sql).all(...this._normalizeParams(params))
    } catch (err) {
      this.logger?.error('SQL 查询失败:', sql.slice(0, 200), err?.message)
      throw dbError('数据库查询失败', err?.message)
    }
  }

  /** @returns {object|null} */
  get(sql, params = []) {
    const rows = this.all(sql, params)
    return rows.length ? rows[0] : null
  }

  /** 写操作，@returns {{changes:number,lastInsertRowid:number}} */
  run(sql, params = []) {
    try {
      const r = this.raw.prepare(sql).run(...this._normalizeParams(params))
      return { changes: Number(r.changes), lastInsertRowid: Number(r.lastInsertRowid) }
    } catch (err) {
      this.logger?.error('SQL 写入失败:', sql.slice(0, 200), err?.message)
      // detail 保留驱动原始信息（含约束名），供上层把 UNIQUE 冲突翻译成友好提示
      throw dbError('数据库写入失败', err?.message)
    }
  }

  /**
   * 直接执行并抛出驱动原始错误（不做包装）。
   * 供需要按约束类型分支处理的上层使用。
   */
  runRaw(sql, params = []) {
    return this.raw.prepare(sql).run(...this._normalizeParams(params))
  }

  /** 单值查询（第一行第一列） */
  scalar(sql, params = []) {
    const row = this.get(sql, params)
    if (!row) return null
    return Object.values(row)[0]
  }

  _normalizeParams(params) {
    if (params === undefined || params === null) return []
    if (!Array.isArray(params)) return [params]
    return params.map((v) => {
      if (v === undefined) return null
      if (typeof v === 'boolean') return v ? 1 : 0
      return v
    })
  }

  /**
   * 事务包装。支持嵌套（内层复用外层事务，避免 SAVEPOINT 复杂度）。
   * @template T
   * @param {() => T} fn
   * @returns {T}
   */
  tx(fn) {
    if (this._txDepth > 0) return fn()
    this._txDepth++
    this.raw.exec('BEGIN IMMEDIATE')
    try {
      const result = fn()
      this.raw.exec('COMMIT')
      return result
    } catch (err) {
      try {
        this.raw.exec('ROLLBACK')
      } catch (rollbackErr) {
        this.logger?.error('事务回滚失败:', rollbackErr?.message)
      }
      throw err
    } finally {
      this._txDepth--
    }
  }

  /** 批量插入（同一事务） */
  insertMany(sql, rows) {
    if (!rows?.length) return 0
    return this.tx(() => {
      const stmt = this.raw.prepare(sql)
      let count = 0
      for (const row of rows) {
        stmt.run(...this._normalizeParams(row))
        count++
      }
      return count
    })
  }

  close() {
    try {
      this.raw?.close()
    } catch (err) {
      this.logger?.warn('关闭数据库异常:', err?.message)
    }
    this.raw = null
  }

  /** 健康检查信息 */
  health() {
    try {
      const version = this.scalar('SELECT sqlite_version() AS v')
      const journal = this.scalar('PRAGMA journal_mode')
      const fk = this.scalar('PRAGMA foreign_keys')
      const tables = this.all(
        "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"
      ).map((r) => r.name)
      return { ok: true, driver: this.driver, file: this.file, version, journal, foreignKeys: !!fk, tables }
    } catch (err) {
      return { ok: false, driver: this.driver, file: this.file, message: err?.message }
    }
  }
}

export async function openDatabase(opts) {
  const db = new Db(opts)
  await db.open()
  return db
}

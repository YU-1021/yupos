/**
 * 轻量结构化日志：控制台 + 按天滚动文件。
 * 不依赖第三方库，避免 electron-log 之类在打包/签名环节的额外变数。
 */

import fs from 'node:fs'
import path from 'node:path'
import util from 'node:util'

const LEVELS = { debug: 10, info: 20, warn: 30, error: 40 }

function pad(n, len = 2) {
  return String(n).padStart(len, '0')
}

function ts(d = new Date()) {
  return (
    `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ` +
    `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}.${pad(d.getMilliseconds(), 3)}`
  )
}

function dayStamp(d = new Date()) {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
}

export class Logger {
  /**
   * @param {{ dir?: string, level?: string, name?: string, console?: boolean, keepDays?: number }} opts
   */
  constructor(opts = {}) {
    this.dir = opts.dir || null
    this.name = opts.name || 'app'
    this.level = LEVELS[opts.level] ?? LEVELS.info
    this.toConsole = opts.console !== false
    this.keepDays = opts.keepDays ?? 30
    this._stream = null
    this._streamDay = null
    if (this.dir) {
      try {
        fs.mkdirSync(this.dir, { recursive: true })
      } catch {
        this.dir = null
      }
    }
  }

  child(name) {
    return new Logger({ dir: this.dir, name, level: this.levelName(), console: this.toConsole })
  }

  levelName() {
    return Object.keys(LEVELS).find((k) => LEVELS[k] === this.level) || 'info'
  }

  setLevel(level) {
    if (LEVELS[level]) this.level = LEVELS[level]
  }

  setDir(dir) {
    this.dir = dir
    try {
      fs.mkdirSync(dir, { recursive: true })
    } catch {
      this.dir = null
    }
    this._stream = null
  }

  filePath(day = dayStamp()) {
    return this.dir ? path.join(this.dir, `${this.name}-${day}.log`) : null
  }

  _ensureStream() {
    if (!this.dir) return null
    const day = dayStamp()
    if (this._stream && this._streamDay === day) return this._stream
    try {
      this._stream?.end()
      this._stream = fs.createWriteStream(this.filePath(day), { flags: 'a' })
      this._streamDay = day
    } catch {
      this._stream = null
    }
    return this._stream
  }

  _write(level, args) {
    if (LEVELS[level] < this.level) return
    const text = args
      .map((a) => (typeof a === 'string' ? a : util.inspect(a, { depth: 4, breakLength: 160 })))
      .join(' ')
    const line = `${ts()} [${level.toUpperCase().padEnd(5)}] [${this.name}] ${text}`

    if (this.toConsole) {
      const fn = level === 'error' ? console.error : level === 'warn' ? console.warn : console.log
      fn(line)
    }
    const stream = this._ensureStream()
    if (stream) stream.write(line + '\n')
  }

  debug(...a) {
    this._write('debug', a)
  }
  info(...a) {
    this._write('info', a)
  }
  warn(...a) {
    this._write('warn', a)
  }
  error(...a) {
    this._write('error', a)
  }

  /** 清理超过保留天数的日志 */
  rotate() {
    if (!this.dir) return
    try {
      const cutoff = Date.now() - this.keepDays * 86400_000
      for (const f of fs.readdirSync(this.dir)) {
        if (!f.startsWith(`${this.name}-`) || !f.endsWith('.log')) continue
        const full = path.join(this.dir, f)
        if (fs.statSync(full).mtimeMs < cutoff) fs.unlinkSync(full)
      }
    } catch {
      /* 清理失败不影响主流程 */
    }
  }

  close() {
    try {
      this._stream?.end()
    } catch {
      /* ignore */
    }
    this._stream = null
  }
}

export function createLogger(opts) {
  return new Logger(opts)
}

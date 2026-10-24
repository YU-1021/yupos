/**
 * 时间工具。
 * 约定：数据库内时间统一存本地时间的 'YYYY-MM-DD HH:mm:ss' 文本，
 * 便于按日期区间直接做字符串比较与索引。
 */

function pad(n, len = 2) {
  return String(n).padStart(len, '0')
}

/** Date → 'YYYY-MM-DD HH:mm:ss' */
export function formatDateTime(d = new Date()) {
  const dt = d instanceof Date ? d : new Date(d)
  return (
    `${dt.getFullYear()}-${pad(dt.getMonth() + 1)}-${pad(dt.getDate())} ` +
    `${pad(dt.getHours())}:${pad(dt.getMinutes())}:${pad(dt.getSeconds())}`
  )
}

/** Date → 'YYYY-MM-DD' */
export function formatDate(d = new Date()) {
  const dt = d instanceof Date ? d : new Date(d)
  return `${dt.getFullYear()}-${pad(dt.getMonth() + 1)}-${pad(dt.getDate())}`
}

/** 'YYYY-MM-DD' | 'YYYY-MM-DD HH:mm:ss' → 'YYYYMMDDHHmmss'（微信 time_start/time_expire 格式） */
export function toWxTime(d = new Date()) {
  const dt = d instanceof Date ? d : new Date(d)
  return (
    `${dt.getFullYear()}${pad(dt.getMonth() + 1)}${pad(dt.getDate())}` +
    `${pad(dt.getHours())}${pad(dt.getMinutes())}${pad(dt.getSeconds())}`
  )
}

/** 微信 time_end 'yyyyMMddHHmmss' → 'YYYY-MM-DD HH:mm:ss'（失败则原样返回） */
export function fromWxTime(s) {
  const v = String(s || '')
  if (!/^\d{14}$/.test(v)) return v || null
  return (
    `${v.slice(0, 4)}-${v.slice(4, 6)}-${v.slice(6, 8)} ` +
    `${v.slice(8, 10)}:${v.slice(10, 12)}:${v.slice(12, 14)}`
  )
}

export const now = () => formatDateTime(new Date())
export const today = () => formatDate(new Date())

/** 今天 00:00:00 ~ 23:59:59 */
export function todayRange() {
  const d = today()
  return { from: `${d} 00:00:00`, to: `${d} 23:59:59` }
}

/** 把日期区间参数规范化为可比较的边界字符串 */
export function normalizeDateRange(from, to) {
  const f = from && String(from).trim()
  const t = to && String(to).trim()
  const start = f ? (f.length === 10 ? `${f} 00:00:00` : f) : null
  const end = t ? (t.length === 10 ? `${t} 23:59:59` : t) : null
  return { start, end }
}

export function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms))
}

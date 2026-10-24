/**
 * 标识生成：订单号、随机串、请求号。
 * 全部使用 node:crypto，无第三方依赖。
 */

import crypto from 'node:crypto'
import { formatDate } from './time.js'

/** 随机字符串（微信 nonce_str，不长于 32 位） */
export function nonceStr(len = 32) {
  return crypto.randomBytes(Math.ceil(len / 2)).toString('hex').slice(0, len).toUpperCase()
}

/** UUID v4 */
export function uuid() {
  return crypto.randomUUID()
}

/**
 * 规则化流水号：prefix + yyyyMMdd + '-' + 4 位序号
 * 例：Y20261024-0007
 * 序号由调用方（数据库当日最大序号 + 1）传入，保证当日单调递增且可读。
 */
export function buildOrderNo({ prefix = 'Y', date = formatDate(), seq = 1 } = {}) {
  const seqText = String(Math.max(1, Number(seq) || 1)).padStart(4, '0')
  return `${prefix}${String(date).replace(/-/g, '')}-${seqText}`
}

/** 从订单号解析日期与序号，解析失败返回 null */
export function parseOrderNo(orderNo) {
  const m = /^([A-Za-z]*)(\d{8})-(\d{1,6})$/.exec(String(orderNo || ''))
  if (!m) return null
  const [, prefix, ymd, seq] = m
  return {
    prefix,
    date: `${ymd.slice(0, 4)}-${ymd.slice(4, 6)}-${ymd.slice(6, 8)}`,
    seq: Number(seq)
  }
}

/** 微信 out_trade_no：仅允许字母数字与 _-|*，长度 ≤32 */
export function toOutTradeNo(orderNo) {
  const cleaned = String(orderNo || '').replace(/[^0-9A-Za-z_\-|*]/g, '')
  return cleaned.slice(0, 32)
}

/** 付款码脱敏：仅保留后 4 位 */
export function maskAuthCode(authCode) {
  const v = String(authCode || '')
  return v.length <= 4 ? '*'.repeat(v.length) : `****${v.slice(-4)}`
}

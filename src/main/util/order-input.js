/**
 * 订单输入规范化（纯函数，便于单测与复用）。
 */

import { badRequest } from './errors.js'

/**
 * 桌号：大排档场景只需纯数字（1、2、3…），允许留空表示打包带走。
 * 之所以限定数字：桌号要参与排序与按桌筛选，自由文本会让"12 号桌"排到"2 号桌"前面。
 * @returns {string|null}
 */
export function normalizeTableNo(value) {
  if (value === null || value === undefined) return null
  const text = String(value).trim()
  if (text === '') return null
  if (!/^\d{1,4}$/.test(text)) {
    throw badRequest('桌号只能是 1~4 位数字，或留空（打包带走）')
  }
  return text
}

/** 桌号排序键：数字升序，空桌号（打包）排最后 */
export function tableSortKey(tableNo) {
  if (!tableNo) return Number.MAX_SAFE_INTEGER
  const n = Number(tableNo)
  return Number.isFinite(n) ? n : Number.MAX_SAFE_INTEGER - 1
}

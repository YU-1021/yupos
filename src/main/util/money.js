/**
 * 金额工具：内部一律以"分"为整数存储与计算，避免浮点误差。
 * 对齐微信支付 total_fee（整数，单位分）。
 */

/** 元 → 分（四舍五入到整数分） */
export function yuanToCent(yuan) {
  if (yuan === null || yuan === undefined || yuan === '') return 0
  const n = typeof yuan === 'number' ? yuan : Number(String(yuan).trim())
  if (!Number.isFinite(n)) return 0
  return Math.round(n * 100)
}

/** 分 → 元字符串（两位小数） */
export function centToYuan(cent) {
  const n = Number(cent) || 0
  return (n / 100).toFixed(2)
}

/** 分 → 元（数值） */
export function centToYuanNumber(cent) {
  return Number(((Number(cent) || 0) / 100).toFixed(2))
}

/** 求和，全部按分 */
export function sumCent(list, pick = (x) => x) {
  return (list || []).reduce((acc, item) => acc + (Number(pick(item)) || 0), 0)
}

/** 校验是否为合法的非负整数分 */
export function isValidCent(cent) {
  return Number.isInteger(cent) && cent >= 0
}

/**
 * 出菜单 / 加菜单（前台给顾客与服务员核对用）。
 *
 * 与「顾客小票」的区别：
 *   顾客小票 = **结算后**打印，带单价、合计、支付方式，给顾客带走
 *   出菜单   = **开单后**打印，只有菜名与数量、**不含任何价格**，
 *              给服务员上菜核对 / 顾客确认点了什么
 *   加菜单   = 加菜后单独打一张，只列本次新增的菜（同样不含价格）
 *
 * 为什么单独做一套而不是复用厨房单：
 *   厨房单的抬头与措辞是给厨房看的（"请核对桌号与数量""请厨房停做"），
 *   直接拿给顾客很怪。这里保留"无价格"这一关键点，换成顾客视角的文案。
 */

import { createBuilder, ALIGN, twoCols, displayWidth } from '../escpos.js'
import { formatDateTime } from '../../util/time.js'

/** 单据类型 */
export const SLIP_TYPE = {
  /** 出菜单：当前整单的菜品清单 */
  ORDER: 'ORDER',
  /** 加菜单：本次新增的菜 */
  ADD: 'ADD'
}

const SLIP_TITLE = {
  [SLIP_TYPE.ORDER]: '出 菜 单',
  [SLIP_TYPE.ADD]: '加 菜 单'
}

const SLIP_TAG = {
  [SLIP_TYPE.ORDER]: '请核对已点菜品',
  [SLIP_TYPE.ADD]: '本次新增'
}

/** 按显示宽度补齐（中文占两列） */
function padTo(text, width) {
  const w = displayWidth(text)
  if (w >= width) return text
  return text + ' '.repeat(width - w)
}

/**
 * 文本版出菜单（RAW 打不出来时走系统打印兜底）
 *
 * @param {{
 *   shopName:string,
 *   order:object,
 *   items:Array<{dish_name:string, qty:number, remark?:string, is_addition?:boolean}>,
 *   slipType?:'ORDER'|'ADD',
 *   cols?:number,
 *   printTime?:string,
 *   printRemark?:boolean
 * }} data
 * @returns {string}
 */
export function renderOrderSlipText({
  shopName,
  order,
  items = [],
  slipType = SLIP_TYPE.ORDER,
  cols = 32,
  printTime,
  printRemark = true
}) {
  const lines = []
  const push = (s = '') => lines.push(s)
  const title = SLIP_TITLE[slipType] || SLIP_TITLE[SLIP_TYPE.ORDER]

  push(shopName || '')
  push('='.repeat(cols))
  push(centered(title, cols))
  push(centered(`—— ${SLIP_TAG[slipType] || ''} ——`, cols))
  push('='.repeat(cols))
  push(twoCols('桌号', order.table_no ? `${order.table_no} 号桌` : '打包带走', cols))
  push(twoCols('单号', order.order_no, cols))
  if (order.people_count) push(twoCols('人数', `${order.people_count} 人`, cols))
  push(twoCols('时间', (printTime || formatDateTime()).slice(5, 16), cols))
  push('='.repeat(cols))

  // 菜名独占一行：中文菜名长，硬套三列会截断（和厨房单踩过同一个坑）
  const nameWidth = Math.max(12, cols - 8)
  let totalQty = 0
  for (const it of items) {
    const qty = Number(it.qty) || 0
    if (qty <= 0) continue
    totalQty += qty
    push(padTo(it.dish_name, nameWidth) + padLeft(String(qty), cols - nameWidth))
    if (printRemark && it.remark) push(`  ▶ ${it.remark}`)
  }

  push('='.repeat(cols))
  push(twoCols('共', `${totalQty} 件`, cols))
  if (printRemark && order.remark) push(`整单备注：${order.remark}`)
  push('')
  push(centered('上菜后请核对，如需加菜请告知服务员', cols))
  push('')
  return lines.join('\n')
}

function centered(s, w) {
  const width = displayWidth(s)
  if (width >= w) return s
  return ' '.repeat(Math.floor((w - width) / 2)) + s
}

function padLeft(s, w) {
  const width = displayWidth(s)
  if (width >= w) return s
  return ' '.repeat(w - width) + s
}

/** ESC/POS 字节：出菜单/加菜单（无价格） */
export function buildOrderSlipBuffer(data, { cutMode = 0 } = {}) {
  const cols = Number(data?.cols) || 32
  const printRemark = data?.printRemark !== false
  const slipType = data?.slipType || SLIP_TYPE.ORDER
  const b = createBuilder({ paperCols: cols })

  b.blank(1)
  if (data.shopName) b.center(data.shopName)
  b.title(SLIP_TITLE[slipType] || '出 菜 单')
  b.center(`—— ${SLIP_TAG[slipType] || ''} ——`)
  b.divider('=')

  b.kv('桌号', data.order.table_no ? `${data.order.table_no} 号桌` : '打包带走')
  b.kv('单号', data.order.order_no)
  if (data.order.people_count) b.kv('人数', `${data.order.people_count} 人`)
  b.kv('时间', (data.printTime || formatDateTime()).slice(5, 16))
  b.divider('=')

  let totalQty = 0
  for (const it of data.items || []) {
    const qty = Number(it.qty) || 0
    if (qty <= 0) continue
    totalQty += qty
    // 菜名放大一行、数量跟在后面：服务员远远也能看清
    b.text(`${it.dish_name}`, { size: 0x01, boldOn: true })
    b.text(`  ×${qty}`)
    if (printRemark && it.remark) b.text(`  ▶ ${it.remark}`)
  }

  b.divider('=')
  b.kv('共', `${totalQty} 件`)
  if (printRemark && data.order.remark) b.text(`整单备注：${data.order.remark}`)
  b.blank(1)
  b.text('上菜后请核对，如需加菜请告知服务员', { align: ALIGN.center })
  b.blank(2)
  b.cut(cutMode)
  return b.build()
}

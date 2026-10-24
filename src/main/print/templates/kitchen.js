/**
 * 厨房小票（分单）。
 *
 * 三类工单，可单独出，也可一次按打印机分组出多张：
 *   1. 原始单（首单）  —— 下单后送厨房
 *   2. 加菜单（ADD）   —— 客人后加的菜，必须单独通知厨房
 *   3. 退菜单（VOID）  —— 客人退的菜，必须单独通知厨房停做
 *
 * 硬性要求：厨房单**不出现任何价格**，只有菜品、数量、桌号/单号、备注。
 */

import { createBuilder, ALIGN, twoCols, displayWidth } from '../escpos.js'
import { formatDateTime } from '../../util/time.js'

/** 工单类型 → 标题 */
const TICKET_TITLE = {
  NORMAL: '厨 房 单',
  ADD: '加 菜 单',
  VOID: '退 菜 单'
}

const TICKET_TAG = {
  NORMAL: '首单',
  ADD: '加菜',
  VOID: '退菜'
}

/**
 * @param {{
 *   shopName:string, order:object, printerName?:string,
 *   section:{ type:'NORMAL'|'ADD'|'VOID', items:Array<{dish_name:string, qty:number, remark?:string}> },
 *   cols?:number, printTime?:string, printRemark?:boolean
 * }} data
 * @returns {string}
 */
export function renderKitchenText({
  shopName,
  order,
  printerName,
  section,
  cols = 32,
  printTime,
  printRemark = true
}) {
  const lines = []
  const push = (s = '') => lines.push(s)
  const title = TICKET_TITLE[section.type] || '厨房单'

  push(centerOf(title, cols))
  push(centerOf(`—— ${TICKET_TAG[section.type] || ''} ——`, cols))
  push('='.repeat(cols))
  push(twoCols('桌号', order.table_no ? `${order.table_no} 号桌` : '打包带走', cols))
  push(twoCols('单号', order.order_no, cols))
  push(twoCols('下单', (order.created_at || '').slice(5, 16) || formatDateTime().slice(5, 16), cols))
  push(twoCols('打印', (printTime || formatDateTime()).slice(5, 16), cols))
  if (order.people_count) push(twoCols('人数', `${order.people_count} 人`, cols))
  if (printerName) push(twoCols('出品口', printerName, cols))
  push('='.repeat(cols))

  // 菜品**不做三列排版**：厨房单没有金额列，硬套列宽会把长菜名截断
  //（例如「蒜蓉小龙虾（大份）」会被切掉尾字）。菜名独占一行更适合厨房看。
  for (const it of section.items) {
    const qty = Number(it.qty) || 0
    if (qty <= 0) continue
    // 退菜用减号前缀，一眼能看出是取消
    const qtyText = section.type === 'VOID' ? `-${qty}` : section.type === 'ADD' ? `+${qty}` : String(qty)
    push(`${it.dish_name}  ×${qtyText}`)
    // 菜品备注是否上厨房单由设置决定（有些店觉得备注会干扰厨师看数量）
    if (printRemark && it.remark) push(`  ▶ ${it.remark}`)
  }

  push('='.repeat(cols))
  if (printRemark && order.remark) push(`整单备注：${order.remark}`)
  if (section.type === 'VOID') push(centerOf('※ 请厨房停做以上菜品 ※', cols))
  if (section.type === 'ADD') push(centerOf('※ 客人加菜，请尽快出品 ※', cols))
  push('')
  push(centerOf('请核对桌号与数量', cols))
  push('')
  return lines.join('\n')
}

/** ESC/POS 字节：厨房单用大字突出数量，且不含价格 */
export function buildKitchenBuffer(data, { cutMode = 0 } = {}) {
  const cols = Number(data?.cols) || 32
  const printRemark = data?.printRemark !== false
  const b = createBuilder({ paperCols: cols })
  b.blank(1)
  b.text(TICKET_TITLE[data.section.type] || '厨房单', { align: ALIGN.center, size: 0x11, boldOn: true })
  b.text(`—— ${TICKET_TAG[data.section.type] || ''} ——`, { align: ALIGN.center })
  b.divider('=')

  b.kv('桌号', data.order.table_no ? `${data.order.table_no} 号桌` : '打包带走')
  b.kv('单号', data.order.order_no)
  b.kv('下单', (data.order.created_at || '').slice(5, 16))
  b.kv('打印', (data.printTime || formatDateTime()).slice(5, 16))
  if (data.order.people_count) b.kv('人数', `${data.order.people_count} 人`)
  if (data.printerName) b.kv('出品口', data.printerName)
  b.divider('=')

  for (const it of data.section.items) {
    const qty = Number(it.qty) || 0
    if (qty <= 0) continue
    const qtyText = data.section.type === 'VOID' ? `-${qty}` : data.section.type === 'ADD' ? `+${qty}` : String(qty)
    // 菜名独占一行放大：厨房在嘈杂环境下也能看清，长菜名不会被列宽截断
    b.text(`${it.dish_name}`, { size: 0x01, boldOn: true })
    b.text(`  ×${qtyText}${printRemark && it.remark ? `   备注：${it.remark}` : ''}`)
    b.blank(1)
  }

  b.divider('=')
  if (printRemark && data.order.remark) b.text(`整单备注：${data.order.remark}`)
  if (data.section.type === 'VOID') b.text('※ 请厨房停做以上菜品 ※', { align: ALIGN.center, boldOn: true })
  if (data.section.type === 'ADD') b.text('※ 客人加菜，请尽快出品 ※', { align: ALIGN.center, boldOn: true })
  b.blank(1)
  b.text('请核对桌号与数量', { align: ALIGN.center })
  b.blank(2)
  b.cut(cutMode)
  return b.build()
}

function centerOf(text, cols) {
  const w = displayWidth(text)
  const pad = Math.max(0, Math.floor((cols - w) / 2))
  return ' '.repeat(pad) + text
}

export { TICKET_TITLE, TICKET_TAG }

/**
 * 顾客小票（整合版）。
 *
 * 关键点：这是**最终版**——退掉的菜不计入、加菜计入，
 * 数量与金额都按"有效数量"呈现，客人看到的就是实际要付的钱。
 * 与订单明细里保留的 NORMAL/ADD/VOID 留痕结构完全解耦。
 */

import { createBuilder, ALIGN, money, twoCols, threeCols, displayWidth } from '../escpos.js'
import { formatDateTime } from '../../util/time.js'

const METHOD_TEXT = {
  CASH: '现金',
  WX_MICROPAY: '微信付款码',
  WX_STATIC_MANUAL: '微信扫码（人工确认）'
}

/**
 * @param {{ order:object, items:Array, payments?:Array, config:object, operatorName?:string, reprint?:boolean }} data
 * @returns {string} 纯文本小票（供 ESC/POS 之外的兜底打印与测试断言）
 */
export function renderReceiptText({ order, items, payments = [], config, operatorName, reprint = false }) {
  const cols = Number(config?.receipt?.paperCols) || 32
  const shop = config?.app?.shopName || '本店'
  const lines = []

  const push = (s = '') => lines.push(s)

  push(centerOf(shop, cols))
  if (config?.app?.shopPhone) push(centerOf(`电话：${config.app.shopPhone}`, cols))
  push(centerOf(config?.receipt?.title || '消费小票', cols))
  push('-'.repeat(cols))

  push(twoCols('单号', order.order_no, cols))
  push(twoCols('桌号', order.table_no ? `${order.table_no} 号桌` : '打包带走', cols))
  if (order.people_count) push(twoCols('人数', `${order.people_count} 人`, cols))
  push(twoCols('时间', order.paid_at || order.created_at || formatDateTime(), cols))
  if (operatorName) push(twoCols('收银', operatorName, cols))
  if (reprint) push(centerOf('*** 补打小票 ***', cols))

  push('-'.repeat(cols))
  push(threeCols('菜品', '数量', '金额', cols))
  push('-'.repeat(cols))

  for (const it of items) {
    const qty = Number(it.effective_qty ?? it.qty) || 0
    if (qty <= 0) continue
    const amount = Number(it.effective_amount_cent ?? it.amount_cent) || 0
    push(threeCols(it.dish_name, String(qty), money(amount), cols))
    if (it.remark) push(`  备注：${it.remark}`)
  }

  push('-'.repeat(cols))
  const totalQty = items.reduce((s, r) => s + (Number(r.effective_qty ?? r.qty) || 0), 0)
  const totalCent = items.reduce((s, r) => s + (Number(r.effective_amount_cent ?? r.amount_cent) || 0), 0)
  push(twoCols('合计件数', String(totalQty), cols))
  push(twoCols('应收合计', `￥${money(totalCent)}`, cols))

  if (payments.length) {
    push('-'.repeat(cols))
    for (const p of payments) {
      push(twoCols(METHOD_TEXT[p.method] || p.method, `￥${money(p.amount_cent)}`, cols))
    }
  } else if (order.pay_method) {
    push('-'.repeat(cols))
    push(twoCols(METHOD_TEXT[order.pay_method] || order.pay_method, `￥${money(totalCent)}`, cols))
  }

  push('-'.repeat(cols))
  if (order.remark) push(`整单备注：${order.remark}`)
  push('')
  push(centerOf(config?.receipt?.footer || '谢谢光临，欢迎再次光临！', cols))
  push('')
  push(centerOf('── 请在此处撕取 ──', cols))
  return lines.join('\n')
}

/** ESC/POS 字节 */
export function buildReceiptBuffer(data, { cutMode = 0 } = {}) {
  const cols = Number(data?.config?.receipt?.paperCols) || 32
  const text = renderReceiptText(data)
  const b = createBuilder({ paperCols: cols })
  b.blank(1)
  const lines = text.split('\n')
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i]
    // 标题区（前 3 行）放大居中
    if (i < 3 && line.trim()) {
      b.text(line, { align: ALIGN.center, size: i === 0 ? 0x11 : 0x00, boldOn: i === 0 })
    } else {
      b.text(line)
    }
  }
  b.blank(2)
  // 单号条码，便于扫码返查
  if (data?.order?.order_no) b.barcode(data.order.order_no, { height: 50 })
  b.blank(2)
  b.cut(cutMode)
  return b.build()
}

function centerOf(text, cols) {
  const w = displayWidth(text)
  const pad = Math.max(0, Math.floor((cols - w) / 2))
  return ' '.repeat(pad) + text
}

export { METHOD_TEXT }

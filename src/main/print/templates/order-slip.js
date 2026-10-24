/**
 * 出菜单 / 加菜单（前台给顾客与服务员核对用）。
 *
 * 与「顾客小票」的区别：
 *   顾客小票 = **结算后**打印，带单价、合计、支付方式，给顾客带走
 *   出菜单   = **开单后**打印，只有菜名与份数、**不含任何价格**，给服务员划菜核对
 *   加菜单   = 加菜后单独打一张，只列本次新增的菜（同样不含价格）
 *
 * 排版参考了 example/xueyuan-web-h5 的 orderTicket.js，抄了三点：
 *   1. **桌号用超大字**放在最上面——服务员远远看一眼就能对上桌
 *   2. **按分类分组**（【热菜】【凉菜】【酒水】），按分类 sort_no 排序，
 *      这样一趟能按档口核对完，不用来回扫
 *   3. 菜名与数量左右对齐、合计右对齐，备注用"没有忌口"兜底
 *
 * 在此基础上多了**按份拆行**：数量 3 就打三行，标"第1份/第2份/第3份"，
 * 因为这是给服务员划菜用的——一份没上就要能指着那一行说"这份还没来"。
 * 数量为 1 的不标份号（一行一菜最干净）。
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

/** 备注为空时的兜底文案（参考项目也用这个口径，避免空行看起来像漏打） */
const NO_REMARK = '没有忌口'

function centered(s, w) {
  const width = displayWidth(s)
  if (width >= w) return s
  return ' '.repeat(Math.floor((w - width) / 2)) + s
}

/** 按分类分组，按分类 sort_no 排序（没有 sort_no 的排最后） */
export function groupByCategory(items, categoryOrder = {}) {
  const groups = new Map()
  for (const it of items) {
    const name = it.category_name || '其他'
    if (!groups.has(name)) groups.set(name, [])
    groups.get(name).push(it)
  }
  return [...groups.entries()].sort(
    (a, b) => (categoryOrder[a[0]] ?? 999) - (categoryOrder[b[0]] ?? 999)
  )
}

/**
 * 把一行菜展开成"每份一行"
 * @returns {Array<{name:string, label:string, remark?:string}>}
 */
export function expandPortions(item) {
  const qty = Number(item.qty) || 0
  const rows = []
  for (let n = 1; n <= qty; n++) {
    rows.push({
      name: item.dish_name,
      // 只有多份才标份号；一份的菜一行足够了
      label: qty > 1 ? `第${n}份` : '',
      remark: item.remark || ''
    })
  }
  return rows
}

/**
 * 文本版出菜单（RAW 打不出来时走系统打印兜底）
 *
 * @param {{
 *   shopName:string,
 *   order:object,
 *   items:Array<{dish_name:string, qty:number, remark?:string, category_name?:string}>,
 *   slipType?:'ORDER'|'ADD',
 *   categoryOrder?:Object<string, number>,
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
  categoryOrder = {},
  cols = 32,
  printTime,
  printRemark = true
}) {
  const lines = []
  const push = (s = '') => lines.push(s)
  const title = SLIP_TITLE[slipType] || SLIP_TITLE[SLIP_TYPE.ORDER]

  // 桌号超大字：这是服务员第一眼要找的信息
  push(centered(order.table_no ? `${order.table_no} 号桌` : '打包带走', cols))
  push(centered(title, cols))
  push(centered(`—— ${SLIP_TAG[slipType] || ''} ——`, cols))
  push('='.repeat(cols))
  if (shopName) push(centered(shopName, cols))
  push(twoCols('单号', order.order_no, cols))
  push(twoCols('时间', (printTime || formatDateTime()).slice(5, 16), cols))
  if (order.people_count) push(twoCols('人数', `${order.people_count} 人`, cols))
  if (printRemark) push(twoCols('备注', order.remark || NO_REMARK, cols))
  push('='.repeat(cols))

  let totalQty = 0
  for (const [category, rows] of groupByCategory(items, categoryOrder)) {
    push(`【${category}】`)
    for (const item of rows) {
      for (const p of expandPortions(item)) {
        if (!p.name) continue
        totalQty += 1
        push(twoCols(` ${p.name}`, p.label, cols))
        if (printRemark && p.remark) push(`   ▶ ${p.remark}`)
      }
    }
  }

  push('='.repeat(cols))
  push(twoCols('共', `${totalQty} 份`, cols))
  push('')
  push(centered('上菜后请核对，如需加菜请告知服务员', cols))
  push('')
  return lines.join('\n')
}

/** ESC/POS 字节：出菜单/加菜单（无价格，桌号超大字） */
export function buildOrderSlipBuffer(data, { cutMode = 0 } = {}) {
  const cols = Number(data?.cols) || 32
  const printRemark = data?.printRemark !== false
  const slipType = data?.slipType || SLIP_TYPE.ORDER
  const b = createBuilder({ paperCols: cols })

  b.blank(1)
  // 桌号用最大字号居中：服务员远远就能对上桌
  b.text(data.order.table_no ? `${data.order.table_no} 号桌` : '打包带走', {
    align: ALIGN.center,
    size: 0x11,
    boldOn: true
  })
  b.text(SLIP_TITLE[slipType] || '出 菜 单', { align: ALIGN.center, boldOn: true })
  b.text(`—— ${SLIP_TAG[slipType] || ''} ——`, { align: ALIGN.center })
  b.divider('=')
  if (data.shopName) b.text(data.shopName, { align: ALIGN.center })
  b.kv('单号', data.order.order_no)
  b.kv('时间', (data.printTime || formatDateTime()).slice(5, 16))
  if (data.order.people_count) b.kv('人数', `${data.order.people_count} 人`)
  if (printRemark) b.kv('备注', data.order.remark || NO_REMARK)
  b.divider('=')

  let totalQty = 0
  for (const [category, rows] of groupByCategory(data.items || [], data.categoryOrder || {})) {
    b.text(`【${category}】`, { boldOn: true })
    for (const item of rows) {
      for (const p of expandPortions(item)) {
        if (!p.name) continue
        totalQty += 1
        // 菜名放大 + 份号右对齐：划菜时一眼一行
        b.text(twoCols(p.name, p.label, cols), { size: 0x01, boldOn: true })
        if (printRemark && p.remark) b.text(`  ▶ ${p.remark}`)
      }
    }
  }

  b.divider('=')
  b.kv('共', `${totalQty} 份`)
  b.blank(1)
  b.text('上菜后请核对，如需加菜请告知服务员', { align: ALIGN.center })
  b.blank(2)
  b.cut(cutMode)
  return b.build()
}

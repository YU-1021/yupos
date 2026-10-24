/**
 * 模拟打印演示：生成几份样例到当前用户桌面，供人工确认排版与内容。
 *
 * 与 selftest 的区别：selftest 用独立数据目录、跑完即清理；
 * 本脚本是"给你看一眼"用的，产物留在桌面。
 *
 * 用法：npm run print:demo
 */

import { openDatabase } from '../src/main/db/db.js'
import { migrate } from '../src/main/db/migrate.js'
import { Store } from '../src/main/db/store.js'
import { createRepositories } from '../src/main/db/repositories.js'
import { createLogger } from '../src/main/util/logger.js'
import { createPrintService } from '../src/main/print/print.service.js'
import { resolveOutputDir } from '../src/main/output-paths.js'
import { loadConfig } from '../shared/config.mjs'
import fs from 'node:fs'
import path from 'node:path'

const logger = createLogger({ dir: null, name: 'demo', level: 'warn' })

// 输出到统一输出目录下的 samples，避免在桌面根目录另建文件夹
const outDir = path.join(resolveOutputDir({ ensure: true }), '样例')
fs.rmSync(outDir, { recursive: true, force: true })
fs.mkdirSync(outDir, { recursive: true })

const db = await openDatabase({ file: ':memory:', logger })
migrate(db, logger)
const store = new Store({ db, logger })
const repos = createRepositories({ store, db, logger })

const config = loadConfig({ env: false })
config.app.shopName = '老王大排档'
config.app.shopPhone = '0755-88886666'
config.receipt.title = '消费小票'
config.receipt.footer = '谢谢光临，欢迎下次再来！'
config.printer.simulate = true
config.printer.simulateDir = outDir

const ctx = {
  logger,
  config,
  db,
  store,
  repos,
  net: { localIPv4: '127.0.0.1', hostname: 'demo' },
  session: { operator: null },
  emit: () => {}
}
const print = createPrintService(ctx)

// ── 造数据：两个分类、几个菜、一台前台机一台厨房机 ──
const hot = store.insert('category', { name: '热菜', sort_no: 10 })
const drink = store.insert('category', { name: '酒水', sort_no: 20 })
const dishes = [
  ['蒜蓉小龙虾（大份）', 16800, hot.id, 'xlg'],
  ['小炒肉', 3800, hot.id, 'xcr'],
  ['拍黄瓜', 1200, hot.id, 'phg'],
  ['冰镇啤酒', 600, drink.id, 'pj'],
  ['米饭', 300, hot.id, 'mf']
].map(([name, price, catId, code]) => {
  const { id } = store.insert('dish', {
    category_id: catId,
    name,
    price_cent: price,
    code,
    print_kitchen: catId === hot.id ? 1 : 0
  })
  return store.getById('dish', id)
})

const receiptPrinter = store.insert('printer', {
  name: '前台小票机（示例）',
  usage: 'receipt',
  paper_cols: 32,
  is_default: 1
})
const kitchenPrinter = store.insert('printer', {
  name: '厨房打印机（示例）',
  usage: 'kitchen',
  paper_cols: 32,
  is_default: 1
})

const operator = store.insert('operator', { name: '小王', role: 'cashier' })

// ── 造一张订单：含加菜与退菜，便于看整合版小票 ──
const orderNo = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
const { id: orderId } = store.insert('order', {
  order_no: orderNo,
  table_no: '6',
  people_count: 3,
  total_cent: 0,
  status: 'PENDING',
  operator_id: operator.id,
  remark: '先上凉菜',
  created_at: '2026-10-24 18:32:00'
})

const rows = [
  { dish: dishes[0], qty: 1, remark: '多放辣' },
  { dish: dishes[1], qty: 1, remark: null },
  { dish: dishes[4], qty: 3, remark: null },
  // 酒水：print_kitchen=0（不送厨房），但出菜单里必须有 —— 服务员也要上
  { dish: dishes[3], qty: 2, remark: null }
]
let seq = 0
for (const r of rows) {
  const catId = r.dish.category_id
  const cat = catId ? store.getById('category', catId) : null
  store.insert('order_item', {
    order_id: orderId,
    dish_id: r.dish.id,
    dish_name: r.dish.name,
    category_id: catId,
    category_name: cat?.name || null,
    price_cent: r.dish.price_cent,
    qty: r.qty,
    amount_cent: r.dish.price_cent * r.qty,
    remark: r.remark,
    print_kitchen: r.dish.print_kitchen,
    kitchen_printer_id: r.dish.print_kitchen ? kitchenPrinter.id : null,
    change_type: 'NORMAL',
    printed_qty: 0,
    seq: seq++
  })
}

// 首单：出一次厨房单
const firstKitchen = await print.printKitchenTickets({ orderId, operatorId: operator.id })

// 加菜：单独出加菜单
const addDish = dishes[2]
const cat2 = store.getById('category', addDish.category_id)
store.insert('order_item', {
  order_id: orderId,
  dish_id: addDish.id,
  dish_name: addDish.name,
  category_id: addDish.category_id,
  category_name: cat2.name,
  price_cent: addDish.price_cent,
  qty: 1,
  amount_cent: addDish.price_cent,
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  change_type: 'ADD',
  change_qty: 1,
  changed_by: operator.id,
  changed_at: '2026-10-24 18:41:00',
  created_at: '2026-10-24 18:41:00'
})
const addKitchen = await print.printKitchenTickets({
  orderId,
  types: ['ADD'],
  operatorId: operator.id
})

// 退菜：出退菜单（客人说小龙虾不要了，退掉 1 份）
const lobsterRow = db.get('SELECT * FROM order_item WHERE order_id = ? AND dish_id = ?', [orderId, dishes[0].id])
store.insert('order_item', {
  order_id: orderId,
  dish_id: lobsterRow.dish_id,
  dish_name: lobsterRow.dish_name,
  category_id: lobsterRow.category_id,
  category_name: lobsterRow.category_name,
  price_cent: lobsterRow.price_cent,
  qty: 1,
  amount_cent: lobsterRow.price_cent,
  remark: '客人退菜',
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  change_type: 'VOID',
  change_qty: 1,
  ref_item_id: lobsterRow.id,
  changed_by: operator.id,
  changed_at: '2026-10-24 18:45:00',
  created_at: '2026-10-24 18:45:00'
})
const voidKitchen = await print.printKitchenTickets({
  orderId,
  types: ['VOID'],
  operatorId: operator.id
})

// 出菜单 / 加菜单（给顾客与服务员核对，无价格）
const orderSlip = await print.printOrderSlip({ orderId, slipType: 'ORDER', operatorId: operator.id })
const addSlip = await print.printOrderSlip({ orderId, slipType: 'ADD', operatorId: operator.id })

// 结算：现金收款 + 打顾客小票（整合版）
const detail = repos.orders.detail(orderId)
db.run(`UPDATE "order" SET status='PAID', pay_method='CASH', paid_cent=?, paid_at=?, confirmed_by=? WHERE id=?`, [
  detail.summary.total_cent,
  '2026-10-24 19:02:00',
  operator.id,
  orderId
])
const receipt = await print.printReceipt({ orderId, operatorId: operator.id })

// 再出四类小票样例：热敏小票 / 厨房单 / 加菜单 / 退菜单
console.log('════════ 示例已生成 ════════')
console.log('输出目录：', outDir)
for (const f of fs.readdirSync(outDir).sort()) {
  console.log('  ', f)
}
console.log('')
console.log('说明：')
console.log('  · .txt 是实际送打印机的内容（人类可读），先看这个')
console.log('  · .bin 是 ESC/POS 原始字节，用于排查指令与 GB18030 编码')
console.log('  · 出菜单 / 加菜单 = 给顾客与服务员核对，**不含任何价格**')
console.log('  · 顾客小票 = 结算后才打，整合版：加菜已并入、退菜已扣除，带价格与支付方式')
console.log('  · 厨房单不含任何价格；首单/加菜单/退菜单各自独立抬头')
console.log('')
console.log('就近查看：', path.join(outDir, path.basename(receipt.filePath || '') || ''))
console.log(`本次生成：首单 ${firstKitchen.tickets.length} 张、加菜单 ${addKitchen.tickets.length} 张、退菜单 ${voidKitchen.tickets.length} 张、顾客小票 1 张`)

db.close()

/**
 * 生成打印模板的比对基准（P3 的验收输入）。
 *
 * 为什么要这么做：小票是**实物**。排版差一个空格、编码差一个字节，
 * 在开发机上完全看不出来，要到实机上才发现"菜名与金额错位""中文变乱码""切不断纸"。
 * 所以拿旧版真实渲染结果当基准，用**逐字节比对**来验收 C# 实现。
 *
 * 产出：dotnet/tests/fixtures/print-templates-v1.json
 *   { 每种单据: { input: {...}, text: "...", binBase64: "..." } }
 * 该文件纯由固定输入生成、不含任何经营数据，可入库以便 CI 复现。
 *
 * 用法：node scripts/make-print-fixture.mjs
 */

import { register } from 'node:module'
import path from 'node:path'
import fs from 'node:fs'
import { pathToFileURL } from 'node:url'

const here = path.resolve('scripts')
register('./alias-loader.mjs', pathToFileURL(here + path.sep).href)

const { renderReceiptText, buildReceiptBuffer } = await import(
  '../src/main/print/templates/receipt.js'
)
const { renderKitchenText, buildKitchenBuffer } = await import(
  '../src/main/print/templates/kitchen.js'
)
const { renderOrderSlipText, buildOrderSlipBuffer } = await import(
  '../src/main/print/templates/order-slip.js'
)
const { decorateItems, sortKeyFor } = await import('../src/main/util/order-items.js')

const OUT = path.resolve('dotnet/tests/fixtures/print-templates-v1.json')

// ── 固定输入：所有时间都是常量，保证基准可复现 ──
const ORDER = {
  id: 1,
  order_no: 'Y20261031-0001',
  table_no: '6',
  people_count: 3,
  total_cent: 7100,
  paid_cent: 7100,
  status: 'PAID',
  pay_method: 'CASH',
  remark: '先上凉菜',
  created_at: '2026-10-31 18:32:00',
  paid_at: '2026-10-31 19:02:00'
}

const RECEIPT_CONFIG = {
  app: { shopName: '老王大排档', shopPhone: '0755-88886666' },
  receipt: { paperCols: 32, title: '消费小票', footer: '谢谢光临，欢迎下次再来！' }
}

// 顾客小票用"已算好有效数量/金额"的明细（对应 OrderLine）
const RECEIPT_ITEMS = [
  { dish_name: '小炒肉', effective_qty: 1, effective_amount_cent: 2800, remark: '少辣' },
  { dish_name: '米饭', effective_qty: 3, effective_amount_cent: 900, remark: null },
  { dish_name: '冰镇啤酒', effective_qty: 2, effective_amount_cent: 1200, remark: null },
  { dish_name: '拍黄瓜', effective_qty: 1, effective_amount_cent: 1200, remark: null },
  // 一条已退光的行：不该出现在小票上
  { dish_name: '蒜蓉小龙虾（大份）', effective_qty: 0, effective_amount_cent: 0, remark: null }
]

// 顾客小票用**原始明细行**：让 C# 侧也走一遍"有效数量计算"，
// 这样比对的不只是排版，还包括"加菜被退后金额怎么算"这类业务算法。
const RECEIPT_RAW_ITEMS = [
  {
    id: 1,
    order_id: 1,
    dish_name: '小炒肉',
    category_name: '热菜',
    price_cent: 2800,
    qty: 1,
    amount_cent: 2800,
    remark: '少辣',
    print_kitchen: 1,
    printed_qty: 1,
    change_type: 'NORMAL',
    change_qty: 0,
    seq: 0,
    is_custom: 0,
    change_printed: 0,
    slip_printed: 0
  },
  {
    id: 2,
    order_id: 1,
    dish_name: '米饭',
    category_name: '热菜',
    price_cent: 300,
    qty: 3,
    amount_cent: 900,
    remark: null,
    print_kitchen: 1,
    printed_qty: 3,
    change_type: 'NORMAL',
    change_qty: 0,
    seq: 0,
    is_custom: 0,
    change_printed: 0,
    slip_printed: 0
  },
  {
    id: 3,
    order_id: 1,
    dish_name: '蒜蓉小龙虾（大份）',
    category_name: '热菜',
    price_cent: 12800,
    qty: 1,
    amount_cent: 12800,
    remark: null,
    print_kitchen: 1,
    printed_qty: 1,
    change_type: 'NORMAL',
    change_qty: 0,
    seq: 0,
    is_custom: 0,
    change_printed: 0,
    slip_printed: 0
  },
  // 加菜两份，随后全退掉 —— 验证"退了加菜金额要扣减"
  {
    id: 4,
    order_id: 1,
    dish_name: '冰镇啤酒',
    category_name: '酒水',
    price_cent: 600,
    qty: 2,
    amount_cent: 1200,
    remark: null,
    print_kitchen: 0,
    printed_qty: 0,
    change_type: 'ADD',
    change_qty: 2,
    seq: 0,
    is_custom: 0,
    change_printed: 1,
    slip_printed: 0,
    changed_at: '2026-10-31 18:40:00'
  },
  {
    id: 5,
    order_id: 1,
    dish_name: '冰镇啤酒',
    category_name: '酒水',
    price_cent: 600,
    qty: 2,
    amount_cent: 1200,
    remark: null,
    print_kitchen: 0,
    printed_qty: 0,
    change_type: 'VOID',
    change_qty: 2,
    ref_item_id: 4,
    seq: 0,
    is_custom: 0,
    change_printed: 0,
    slip_printed: 0,
    changed_at: '2026-10-31 18:45:00'
  },
  // 临时菜品：置顶，不进厨房单
  {
    id: 6,
    order_id: 1,
    dish_name: '老板特调',
    category_name: null,
    price_cent: 8888,
    qty: 1,
    amount_cent: 8888,
    remark: null,
    print_kitchen: 0,
    printed_qty: 0,
    change_type: 'NORMAL',
    change_qty: 0,
    seq: -1,
    is_custom: 1,
    change_printed: 0,
    slip_printed: 0
  }
]

const RECEIPT_PAYMENTS = [{ method: 'CASH', amount_cent: 7100 }]

const SLIP_ITEMS = [
  { dish_name: '小炒肉', qty: 1, remark: '少辣', category_name: '热菜', is_addition: false, id: 1 },
  { dish_name: '米饭', qty: 3, remark: null, category_name: '热菜', is_addition: false, id: 2 },
  { dish_name: '拍黄瓜', qty: 1, remark: null, category_name: '凉菜', is_addition: false, id: 3 },
  { dish_name: '冰镇啤酒', qty: 2, remark: null, category_name: '酒水', is_addition: false, id: 4 }
]

const CATEGORY_ORDER = { 热菜: 1, 凉菜: 2, 酒水: 3 }

// 三种厨房单：首单 / 加菜单 / 退菜单
const KITCHEN_SECTIONS = {
  normal: {
    type: 'NORMAL',
    items: [
      { dish_name: '小炒肉', qty: 1, remark: '多放辣', price_cent: 2800 },
      { dish_name: '米饭', qty: 3, remark: null, price_cent: 300 },
      // 长菜名：验证不被列宽截断
      { dish_name: '蒜蓉小龙虾（大份）', qty: 1, remark: null, price_cent: 12800 },
      // 非厨房菜不该出现在这里（生成器里就不放，由规划层负责过滤）
      { dish_name: '冰镇啤酒', qty: 0, remark: null, price_cent: 600 }
    ]
  },
  add: {
    type: 'ADD',
    items: [{ dish_name: '拍黄瓜', qty: 2, remark: null, price_cent: 1200 }]
  },
  void: {
    type: 'VOID',
    items: [{ dish_name: '蒜蓉小龙虾（大份）', qty: 1, remark: null, price_cent: 12800 }]
  }
}

function toBase64(buffer) {
  return Buffer.from(buffer).toString('base64')
}

const fixtures = {}

// ── 顾客小票 ──
{
  // 用旧版代码先算有效数量、再按展示顺序排序，与旧版 print.service 的真实链路一致
  // （repositories.detail 里就是 decorateItems 之后 sort(sortKeyFor)，漏了排序会让临时菜品没置顶）
  const { items: decoratedRaw } = decorateItems(RECEIPT_RAW_ITEMS)
  const decorated = [...decoratedRaw].sort((a, b) => sortKeyFor(a) - sortKeyFor(b))
  const data = {
    order: ORDER,
    items: decorated,
    payments: RECEIPT_PAYMENTS,
    config: RECEIPT_CONFIG,
    reprint: false
  }
  fixtures.receipt = {
    input: {
      shopName: RECEIPT_CONFIG.app.shopName,
      shopPhone: RECEIPT_CONFIG.app.shopPhone,
      title: RECEIPT_CONFIG.receipt.title,
      footer: RECEIPT_CONFIG.receipt.footer,
      paperCols: RECEIPT_CONFIG.receipt.paperCols,
      reprint: false,
      order: ORDER,
      rawItems: RECEIPT_RAW_ITEMS,
      payments: RECEIPT_PAYMENTS
    },
    text: renderReceiptText(data),
    binBase64: toBase64(buildReceiptBuffer(data, { cutMode: 0 }))
  }

  // 补打版本（会多一行「*** 补打小票 ***」）
  const reprintData = { ...data, reprint: true }
  fixtures.receiptReprint = {
    input: { ...fixtures.receipt.input, reprint: true },
    text: renderReceiptText(reprintData),
    binBase64: toBase64(buildReceiptBuffer(reprintData, { cutMode: 0 }))
  }
}

// ── 出菜单 / 加菜单 ──
for (const [key, slipType] of [['orderSlip', 'ORDER'], ['addSlip', 'ADD']]) {
  const items = slipType === 'ADD' ? [SLIP_ITEMS[2]] : SLIP_ITEMS
  const data = {
    shopName: RECEIPT_CONFIG.app.shopName,
    order: ORDER,
    items,
    slipType,
    categoryOrder: CATEGORY_ORDER,
    cols: 32,
    printTime: '2026-10-31 19:05:00',
    printRemark: true
  }
  fixtures[key] = {
    input: data,
    text: renderOrderSlipText(data),
    binBase64: toBase64(buildOrderSlipBuffer(data, { cutMode: 0 }))
  }
}

// ── 三种厨房单 ──
for (const [key, section] of Object.entries(KITCHEN_SECTIONS)) {
  const data = {
    shopName: RECEIPT_CONFIG.app.shopName,
    order: ORDER,
    printerName: '厨房打印机',
    section,
    cols: 32,
    printTime: '2026-10-31 19:06:00',
    printRemark: true
  }
  fixtures[`kitchen_${key}`] = {
    input: data,
    text: renderKitchenText(data),
    binBase64: toBase64(buildKitchenBuffer(data, { cutMode: 0 }))
  }
}

// 关掉备注的厨房单：验证完全不输出备注
{
  const data = {
    shopName: RECEIPT_CONFIG.app.shopName,
    order: ORDER,
    printerName: '厨房打印机',
    section: KITCHEN_SECTIONS.normal,
    cols: 32,
    printTime: '2026-10-31 19:06:00',
    printRemark: false
  }
  fixtures.kitchen_normal_noRemark = {
    input: data,
    text: renderKitchenText(data),
    binBase64: toBase64(buildKitchenBuffer(data, { cutMode: 0 }))
  }
}

// ── 80mm 纸宽（48 列）：验证排版随纸宽变化 ──
{
  const data = {
    shopName: RECEIPT_CONFIG.app.shopName,
    order: ORDER,
    items: SLIP_ITEMS,
    slipType: 'ORDER',
    categoryOrder: CATEGORY_ORDER,
    cols: 48,
    printTime: '2026-10-31 19:05:00',
    printRemark: true
  }
  fixtures.orderSlip48 = {
    input: data,
    text: renderOrderSlipText(data),
    binBase64: toBase64(buildOrderSlipBuffer(data, { cutMode: 0 }))
  }
}

// 半切纸
{
  const data = {
    shopName: RECEIPT_CONFIG.app.shopName,
    order: ORDER,
    printerName: '厨房打印机',
    section: KITCHEN_SECTIONS.add,
    cols: 32,
    printTime: '2026-10-31 19:06:00',
    printRemark: true
  }
  fixtures.kitchen_add_halfCut = {
    input: { ...data, cutMode: 1 },
    text: renderKitchenText(data),
    binBase64: toBase64(buildKitchenBuffer(data, { cutMode: 1 }))
  }
}

const summary = Object.fromEntries(
  Object.entries(fixtures).map(([k, v]) => [k, `${Buffer.from(v.binBase64, 'base64').length} bytes`])
)

fs.writeFileSync(
  OUT,
  `${JSON.stringify({ generatedBy: 'scripts/make-print-fixture.mjs', cases: fixtures }, null, 2)}\n`,
  'utf8'
)

console.log('打印模板基准已生成')
console.log('  文件 :', OUT)
console.log('  用例 :', Object.keys(fixtures).length)
for (const [k, v] of Object.entries(summary)) console.log(`    ${k.padEnd(26)} ${v}`)

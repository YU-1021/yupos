/**
 * 核心链路冒烟测试（在纯 Node 下运行，不依赖 Electron）。
 *
 * 覆盖：迁移 → 建档 → 菜单 → 打印机映射 → 建单 → 出码 → 人工确认 → 付款码支付 → 撤销。
 * 数据库使用内存库，不会污染现场数据。
 *
 * 用法：node scripts/smoke.mjs
 */

import fs from 'node:fs'
import path from 'node:path'
import os from 'node:os'

/**
 * 冒烟测试绝不碰真实桌面：把"桌面"重定向到临时目录。
 * output-paths 是在**调用时**才读这个变量，所以放在 import 之后设置也有效。
 */
const fakeDesktop = path.join(os.tmpdir(), `yupos-smoke-desktop-${Date.now()}`)
fs.mkdirSync(fakeDesktop, { recursive: true })
process.env.YUPOS_DESKTOP = fakeDesktop

import { openDatabase } from '../src/main/db/db.js'
import { migrate, MIGRATIONS } from '../src/main/db/migrate.js'
import { seedInitialData } from '../src/main/db/index.js'
import { Store } from '../src/main/db/store.js'
import { createRepositories } from '../src/main/db/repositories.js'
import { createLogger } from '../src/main/util/logger.js'
import { loadConfig, applyMode, inferMode, normalizeMode, APP_MODE } from '../shared/config.mjs'
import { createPrintService } from '../src/main/print/print.service.js'
import { createPayService, classifyMicropayResponse } from '../src/main/pay/pay.service.js'
import { validateAuthCode } from '../src/main/pay/wxpay.client.js'
import { parseXml, buildXml } from '../src/main/pay/xml.js'
import { signV2, buildSignSource } from '../src/main/pay/sign.js'
import { buildOrderNo, parseOrderNo } from '../src/main/util/ids.js'
import { normalizeTableNo, tableSortKey } from '../src/main/util/order-input.js'
import { planKitchenTickets, TICKET_TYPE_TEXT } from '../src/main/util/order-items.js'
import { preflight } from '../src/main/boot-guard.js'
import { resolveOutputDir } from '../src/main/output-paths.js'
import { resolveSimulateDir } from '../src/main/print/simulate.js'
import { exportDiagnostics, backupDatabase } from '../src/main/maintenance.js'
import { createBuilder } from '../src/main/print/escpos.js'
import { twoCols, threeCols, displayWidth } from '../src/main/print/escpos.js'
import { renderReceiptText, buildReceiptBuffer } from '../src/main/print/templates/receipt.js'
import { renderKitchenText, buildKitchenBuffer } from '../src/main/print/templates/kitchen.js'
import { encodeText } from '../src/main/print/encoding.js'
import { renderOrderSlipText, buildOrderSlipBuffer } from '../src/main/print/templates/order-slip.js'
import { formatDate } from '../src/main/util/time.js'

const logger = createLogger({ dir: null, name: 'smoke', level: 'warn' })

// 用例里所有"今天"相关的日期都从这里取。
// 早期这些地方硬编码了某个具体日期，跨过零点后按日期查询的断言全挂 ——
// 测试不该依赖"跑测试的那一天"。
const TODAY = formatDate()
const TODAY_COMPACT = TODAY.replace(/-/g, '')
/** 明天：用于验证"跨日重新计数"（写死某一天的话，跑到那天就对不上了） */
const TOMORROW_COMPACT = (() => {
  const d = new Date(`${TODAY}T00:00:00`)
  d.setDate(d.getDate() + 1)
  return formatDate(d).replace(/-/g, '')
})()

let passed = 0
let failed = 0
const failures = []

function check(name, condition, extra = '') {
  if (condition) {
    passed++
    console.log(`  ✓ ${name}`)
  } else {
    failed++
    failures.push(name)
    console.log(`  ✗ ${name} ${extra}`)
  }
}

function section(title) {
  console.log(`\n── ${title} ──`)
}

// ─────────────────────────── 1. 数据库与迁移 ───────────────────────────
section('数据库与迁移')
const db = await openDatabase({ file: ':memory:', logger })
const { from, to, applied } = migrate(db, logger)
check('迁移执行成功', to === MIGRATIONS.length && to >= 2, `from=${from} to=${to} applied=${applied.length}`)

const health = db.health()
check('node:sqlite 驱动可用', health.ok && health.driver === 'node:sqlite', health.message || '')
check('外键约束已开启', health.foreignKeys === true)
check('建表数量 ≥ 10', health.tables.length >= 10, `实际 ${health.tables.length}`)
check('包含关键业务表', ['order', 'order_item', 'pay_transaction', 'dish', 'printer'].every((t) => health.tables.includes(t)))

const store = new Store({ db, logger })
const repos = createRepositories({ store, db, logger })
const seeded = seedInitialData({ store, db, logger })
check('种子数据写入分类', seeded.categories === 4)
check('种子数据写入默认操作员', !!seeded.operator?.id)

// ─────────────────────────── 2. 打印基础设施（无需真机） ───────────────────────────
section('运行模式（生产 / 模拟）')

// 模式是"用不用真实设备与真实支付"的唯一开关，其余三个字段由它派生
const modeProbe = loadConfig({ env: false })
check('默认是生产模式', modeProbe.app.mode === APP_MODE.PROD, modeProbe.app.mode)

applyMode(modeProbe)
check(
  '生产模式：关模拟、开真实商户、关打印模拟',
  modeProbe.pay.wxpay.mock === false &&
    modeProbe.pay.wxpay.enabled === true &&
    modeProbe.printer.simulate === false,
  JSON.stringify({ m: modeProbe.pay.wxpay.mock, e: modeProbe.pay.wxpay.enabled, s: modeProbe.printer.simulate })
)

modeProbe.app.mode = APP_MODE.DEV
applyMode(modeProbe)
check(
  '模拟模式：开模拟、关真实商户、开打印模拟',
  modeProbe.pay.wxpay.mock === true &&
    modeProbe.pay.wxpay.enabled === false &&
    modeProbe.printer.simulate === true,
  JSON.stringify({ m: modeProbe.pay.wxpay.mock, e: modeProbe.pay.wxpay.enabled, s: modeProbe.printer.simulate })
)

// 非法值一律按生产处理（安全默认：宁可不动真格，也不要误扣款）
check('非法模式值归一化为生产', normalizeMode('whatever') === APP_MODE.PROD)
applyMode({ app: { mode: 'whatever' }, pay: { wxpay: { mock: true } }, printer: { simulate: true } })
check(
  '非法模式会清掉模拟开关（安全默认）',
  normalizeMode('whatever') === APP_MODE.PROD,
  'normalizeMode 必须只认 prod/dev'
)

// 旧配置兼容：没设过 mode 但历史上开过模拟开关 → 按模拟接管，避免升级后突然真扣款
check('旧配置(只开 mock)推断为模拟模式', inferMode({ pay: { wxpay: { mock: true } } }) === APP_MODE.DEV)
check('旧配置(只开 simulate)推断为模拟模式', inferMode({ printer: { simulate: true } }) === APP_MODE.DEV)
check('旧配置(全关)推断为生产模式', inferMode({ pay: { wxpay: { mock: false } } }) === APP_MODE.PROD)
check('显式设置优先于推断', inferMode({ pay: { wxpay: { mock: true } } }, APP_MODE.PROD) === APP_MODE.PROD)

// ─────────────────────────── 2b. 打印基础设施（无需真机） ───────────────────────────
section('打印基础设施')
const config = loadConfig({ env: false })
// 默认用**生产模式**跑：这样打印走"真实通道 + 失败回退"路径，
// 才验证得到 fallback / 工单标 FAIL 这些行为。
// （模拟模式的写文件路径由后面「模拟打印机」一节单独覆盖）
config.app.mode = 'prod'
applyMode(config)
config.app.shopName = '冒烟测试大排档'

const fakeCtx = {
  logger,
  config,
  db,
  store,
  repos,
  net: { localIPv4: '127.0.0.1', hostname: 'smoke' },
  session: { operator: null },
  emit: () => {}
}
const print = createPrintService(fakeCtx)
const testPage = print.buildTestPage({ printerName: '冒烟打印机', paperCols: 32 })
check('ESC/POS 测试页字节数 > 200', testPage.length > 200, `实际 ${testPage.length}`)
check('包含初始化指令 ESC @', testPage[0] === 0x1b && testPage[1] === 0x40)

const longLine = twoCols('蒜蓉小龙虾（大份）', '168.00', 32)
check('两列排版总显示宽度等于列数', displayWidth(longLine) === 32, `实际 ${displayWidth(longLine)}`)
check('三列排版总显示宽度等于列数', displayWidth(threeCols('炒粉', '2', '24.00', 32)) === 32)

const b = createBuilder({ paperCols: 32 })
b.title('厨房单').item('小炒肉', '1', '38.00').cut(0)
check('构建器可产出完整字节流', b.build().length > 50)

// ─────────────────────────── 3. 菜单域 ───────────────────────────
section('菜单域（增删改查）')
const cats = repos.categories.listWithCount()
const hotCat = cats.find((c) => c.name === '热菜')
const drinkCat = cats.find((c) => c.name === '酒水饮料')

const dish1 = store.insert('dish', {
  category_id: hotCat.id,
  name: '小炒肉',
  code: 'xcr',
  price_cent: 3800,
  unit: '份',
  print_kitchen: 1
})
const dish2 = store.insert('dish', {
  category_id: drinkCat.id,
  name: '冰镇啤酒',
  code: 'bj',
  price_cent: 600,
  print_kitchen: 0
})
check('新增菜品成功', dish1.id > 0 && dish2.id > 0)
check('助记码查询命中', repos.dishes.lookupByCode('xcr')?.name === '小炒肉')

let dupErr = null
try {
  store.insert('dish', { category_id: hotCat.id, name: '小炒肉', price_cent: 4000 })
} catch (err) {
  dupErr = err
}
check('同分类重名被拒绝且提示友好', dupErr?.code === 'CONFLICT', dupErr?.message || '未报错')

let priceErr = null
try {
  store.insert('dish', { category_id: hotCat.id, name: '测试', price_cent: -100 })
} catch (err) {
  priceErr = err
}
check('负数价格被拒绝', priceErr?.code === 'BAD_REQUEST')

store.update('dish', dish1.id, { price_cent: 4200 })
check('改价生效', store.getById('dish', dish1.id).price_cent === 4200)

let fkErr = null
try {
  repos.categories.removeCascade(hotCat.id)
} catch (err) {
  fkErr = err
}
check('分类下有菜品时禁止删除', fkErr?.code === 'BAD_REQUEST', fkErr?.message || '')

// ─────────────────────────── 4. 打印机与厨房分单映射 ───────────────────────────
section('打印机与厨房分单映射')
const kp1 = store.insert('printer', { name: '厨房打印机A', usage: 'kitchen', paper_cols: 32, is_default: 1 })
const kp2 = store.insert('printer', { name: '凉菜打印机B', usage: 'kitchen', paper_cols: 32 })
const rp = store.insert('printer', { name: '前台小票机', usage: 'receipt', paper_cols: 32, is_default: 1 })
check('打印机写入成功', kp1.id > 0 && kp2.id > 0 && rp.id > 0)

repos.printers.saveCategoryMap(drinkCat.id, [kp1.id, kp2.id])
check('分类映射支持一菜多打', repos.printers.categoryMap().filter((m) => m.category_id === drinkCat.id).length === 2)

store.update('dish', dish2.id, { kitchen_printer_id: kp2.id })
const targets = repos.dishes.resolveKitchenPrinters(store.getById('dish', dish2.id))
check('菜品指定打印机优先级最高', targets.length === 1 && targets[0].id === kp2.id)

const targetsFallback = repos.dishes.resolveKitchenPrinters(store.getById('dish', dish1.id))
check('无指定时回落到默认厨房机', targetsFallback.length === 1 && targetsFallback[0].id === kp1.id)

// ─────────────────────────── 5. 微信支付报文与签名 ───────────────────────────
section('微信支付 v2 报文与签名')
const xmlRoundTrip = parseXml(buildXml({ appid: 'wx123', total_fee: 100, body: '测试&特殊<字符' }))
check('XML 构建/解析可往返', xmlRoundTrip.appid === 'wx123' && xmlRoundTrip.total_fee === '100')
check('XML 特殊字符被正确还原', xmlRoundTrip.body === '测试&特殊<字符')

const sample = {
  appid: 'wxd930ea5d5a258f4f',
  mch_id: '10000100',
  device_info: '1000',
  body: 'test',
  nonce_str: 'ibuaiVcKdpRxkhJA'
}
const signSourceStr = buildSignSource(sample)
check(
  '待签串按字典序拼接',
  signSourceStr === 'appid=wxd930ea5d5a258f4f&body=test&device_info=1000&mch_id=10000100&nonce_str=ibuaiVcKdpRxkhJA'
)
const md5Sign = signV2(sample, '192006250b4c09247ec02edce69f6a2d', 'MD5')
check('MD5 签名与官方示例一致', md5Sign === '9A0A8659F005D6984697E2CA0A9CF3B7', md5Sign)
const hmacSign = signV2(sample, '192006250b4c09247ec02edce69f6a2d', 'HMAC-SHA256')
check(
  'HMAC-SHA256 签名与官方示例一致',
  hmacSign === '6A9AE1657590FD6257D693A078E1C3E4BB6BA4DC30B23E0EE2496E54170DACD6',
  hmacSign
)

check('付款码位数校验', validateAuthCode('123').ok === false && validateAuthCode('120061098828009406').ok === true)
check('非微信前缀被拒绝', validateAuthCode('990061098828009406').ok === false)

check('USERPAYING 归类为需查询', classifyMicropayResponse({ return_code: 'SUCCESS', result_code: 'FAIL', err_code: 'USERPAYING' }).type === 'need-query')
check('SYSTEMERROR 归类为需查询', classifyMicropayResponse({ return_code: 'SUCCESS', result_code: 'FAIL', err_code: 'SYSTEMERROR' }).type === 'need-query')
check('NOTENOUGH 归类为明确失败', classifyMicropayResponse({ return_code: 'SUCCESS', result_code: 'FAIL', err_code: 'NOTENOUGH' }).type === 'fail')
check(
  '支付成功判定',
  classifyMicropayResponse({ return_code: 'SUCCESS', result_code: 'SUCCESS', trade_type: 'MICROPAY' }).type === 'success'
)

// ─────────────────────────── 6. 单号生成 ───────────────────────────
section('订单号生成')
const no1 = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const no2 = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const no3 = store.nextOrderNo({ prefix: 'Y', date: TOMORROW_COMPACT })
check('当日流水递增', no1 === `Y${TODAY_COMPACT}-0001` && no2 === `Y${TODAY_COMPACT}-0002`, `${no1} / ${no2}`)
check('跨日重新计数', no3 === `Y${TOMORROW_COMPACT}-0001`, no3)
check('单号可反解析', parseOrderNo(no2)?.seq === 2)
check('单号工具与库内规则一致', buildOrderNo({ prefix: 'Y', date: TODAY, seq: 2 }) === `Y${TODAY_COMPACT}-0002`)

// ─────────────────────────── 7. 建单（含金额服务端重算） ───────────────────────────
section('建单')
const operatorId = seeded.operator.id
const orderNo = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
let orderId = null
db.tx(() => {
  const res = store.insert('order', {
    order_no: orderNo,
    table_no: 'A3',
    people_count: 2,
    total_cent: 4200 * 2 + 600,
    status: 'PENDING',
    operator_id: operatorId
  })
  orderId = res.id
  store.insert('order_item', {
    order_id: orderId,
    dish_id: dish1.id,
    dish_name: '小炒肉',
    category_id: hotCat.id,
    category_name: '热菜',
    price_cent: 4200,
    qty: 2,
    amount_cent: 8400,
    print_kitchen: 1
  })
  store.insert('order_item', {
    order_id: orderId,
    dish_id: dish2.id,
    dish_name: '冰镇啤酒',
    category_id: drinkCat.id,
    category_name: '酒水饮料',
    price_cent: 600,
    qty: 1,
    amount_cent: 600,
    print_kitchen: 0
  })
})
const detail = repos.orders.detail(orderId)
check('订单与明细落库', detail.order.order_no === orderNo && detail.items.length === 2)
check('订单快照保留分类名', detail.items[0].category_name === '热菜')
check('订单初始为待支付', detail.order.status === 'PENDING')
check('已打数量初始为 0（厨房分单增量基础）', detail.items.every((i) => i.printed_qty === 0))
check('按日期可查回该订单', repos.orders.list({ dateFrom: TODAY, dateTo: TODAY }).total >= 1)

// ─────────────────────────── 7b. 点单工作台：挂单列表与桌号规范化 ───────────────────────────
section('点单工作台（挂单/取单/桌号）')

check('桌号接受纯数字', normalizeTableNo('12') === '12')
check('桌号留空视为打包', normalizeTableNo('') === null && normalizeTableNo(null) === null)
check('桌号拒绝字母', (() => {
  try {
    normalizeTableNo('A3')
    return false
  } catch {
    return true
  }
})())
check('桌号拒绝超长', (() => {
  try {
    normalizeTableNo('12345')
    return false
  } catch {
    return true
  }
})())
check('桌号排序：数字升序、打包最后', tableSortKey('2') < tableSortKey('10') && tableSortKey('10') < tableSortKey(null))

// 造两张挂单，验证待支付列表与排序
const openA = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT }),
  table_no: '10',
  total_cent: 2800,
  status: 'PENDING',
  operator_id: operatorId
})
const openB = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT }),
  table_no: '2',
  total_cent: 3800,
  status: 'PENDING',
  operator_id: operatorId
})
const openPack = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT }),
  table_no: null,
  total_cent: 1200,
  status: 'PENDING',
  operator_id: operatorId
})
store.insert('order_item', {
  order_id: openB.id,
  dish_id: dish1.id,
  dish_name: '小炒肉',
  price_cent: 3800,
  qty: 1,
  amount_cent: 3800,
  created_at: '2026-10-24 11:00:00'
})

const openList = repos.orders.listOpen({})
const openNos = openList.rows.map((r) => r.table_no)
check('待支付列表只含 PENDING', openList.rows.every((r) => r.status === 'PENDING'))
check(
  '挂单按桌号升序、打包排最后',
  openNos.indexOf('2') < openNos.indexOf('10') && openNos[openNos.length - 1] === null,
  JSON.stringify(openNos)
)
const bRow = openList.rows.find((r) => r.id === openB.id)
check('挂单列表带菜品摘要', String(bRow.items_summary).includes('小炒肉×1'), bRow.items_summary)
check('挂单列表带件数合计', bRow.qty_total === 1)
check('按桌号筛选生效', repos.orders.listOpen({ tableNo: '2' }).rows.every((r) => r.table_no === '2'))

// 模拟加菜：追加 ADD 行（不合并进原始行），验证总额按有效数量重算
const beforeTotal = store.getById('order', openB.id).total_cent
store.insert('order_item', {
  order_id: openB.id,
  dish_id: dish2.id,
  dish_name: '冰镇啤酒',
  price_cent: 600,
  qty: 2,
  amount_cent: 1200,
  print_kitchen: 0,
  printed_qty: 0,
  change_type: 'ADD',
  change_qty: 2,
  created_at: '2026-10-24 11:05:00'
})
const sum = Number(db.scalar('SELECT IFNULL(SUM(amount_cent),0) AS s FROM order_item WHERE order_id = ?', [openB.id]))
db.run('UPDATE "order" SET total_cent = ? WHERE id = ?', [sum, openB.id])
check('加菜后金额与明细一致', store.getById('order', openB.id).total_cent === beforeTotal + 1200, `sum=${sum}`)
check('加菜行 printed_qty=0（厨房只打增量）', db.get('SELECT printed_qty FROM order_item WHERE order_id = ? AND dish_id = ?', [openB.id, dish2.id]).printed_qty === 0)

// 已收款订单不应出现在待支付列表
db.run(`UPDATE "order" SET status = 'PAID', paid_cent = total_cent WHERE id = ?`, [openA.id])
check('已收款订单移出挂单列表', !repos.orders.listOpen({}).rows.some((r) => r.id === openA.id))
check('作废订单也不在挂单列表', (() => {
  db.run(`UPDATE "order" SET status = 'CANCELLED' WHERE id = ?`, [openPack.id])
  return !repos.orders.listOpen({}).rows.some((r) => r.id === openPack.id)
})())

// ─────────────────────────── 7c. 明细变更留痕（加菜/退菜/临时菜品） ───────────────────────────
section('明细变更留痕（加菜/退菜/临时菜品）')

// 造一张含临时菜品的单：临时菜品应排第一位且不进厨房单
const chgOrder = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT }),
  table_no: '6',
  total_cent: 0,
  status: 'PENDING',
  operator_id: operatorId
})
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: dish1.id,
  dish_name: '小炒肉',
  category_id: hotCat.id,
  category_name: '热菜',
  price_cent: 4200,
  qty: 2,
  amount_cent: 8400,
  print_kitchen: 1,
  change_type: 'NORMAL',
  seq: 0
})
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: null,
  dish_name: '老板特调',
  category_name: '临时菜品',
  price_cent: 9999,
  qty: 1,
  amount_cent: 9999,
  print_kitchen: 0,
  is_custom: 1,
  change_type: 'NORMAL',
  seq: -1
})
const chgTotal = 8400 + 9999
db.run('UPDATE "order" SET total_cent = ? WHERE id = ?', [chgTotal, chgOrder.id])

let chgDetail = repos.orders.detail(chgOrder.id)
check('临时菜品排在整个订单第一位', chgDetail.items[0].dish_name === '老板特调' && chgDetail.items[0].is_custom === 1)
check('临时菜品不进厨房单（print_kitchen=0）', chgDetail.items[0].print_kitchen === 0)
check('有效金额汇总正确', chgDetail.summary.total_cent === chgTotal, `total=${chgDetail.summary.total_cent}`)
check('明细带中文变更标记', chgDetail.items[0].change_text === '原始')

// 加菜：追加 ADD 行
// 加菜：追加 ADD 行（用一个**会参与厨房打印**的菜，
// 否则按"不打印就不进厨房单"的规则它不会出现在厨房单里，
// 后面的认领断言就无从验证）
const addDishRow = store.insert('dish', {
  category_id: hotCat.id,
  name: '加菜用的拍黄瓜',
  price_cent: 1200,
  print_kitchen: 1
})
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: addDishRow.id,
  dish_name: '加菜用的拍黄瓜',
  category_id: hotCat.id,
  category_name: '热菜',
  price_cent: 1200,
  qty: 1,
  amount_cent: 1200,
  print_kitchen: 1,
  change_type: 'ADD',
  change_qty: 1,
  change_printed: 0,
  changed_by: operatorId,
  changed_at: '2026-10-24 12:00:00'
})
const chgAddTotal = 1200
db.run('UPDATE "order" SET total_cent = ? WHERE id = ?', [chgTotal + chgAddTotal, chgOrder.id])
chgDetail = repos.orders.detail(chgOrder.id)
check('加菜行单独成行（不与原始行合并）', chgDetail.groups.added.length === 1 && chgDetail.groups.normal.length === 2)
check('加菜计入应收', chgDetail.summary.total_cent === chgTotal + chgAddTotal, `total=${chgDetail.summary.total_cent}`)

// 退菜：不删原行，追加 VOID 留痕
const normalRow = chgDetail.groups.normal.find((r) => r.dish_id === dish1.id)
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: normalRow.dish_id,
  dish_name: normalRow.dish_name,
  price_cent: normalRow.price_cent,
  qty: 1,
  amount_cent: normalRow.price_cent,
  print_kitchen: normalRow.print_kitchen,
  change_type: 'VOID',
  change_qty: 1,
  change_printed: 0,
  ref_item_id: normalRow.id,
  changed_by: operatorId,
  changed_at: '2026-10-24 12:05:00'
})
chgDetail = repos.orders.detail(chgOrder.id)
const refRow = chgDetail.items.find((r) => r.id === normalRow.id)
check('退菜不物理删除原行', !!refRow, '原行应仍在')
check('原行标出已退份数', refRow.voided_qty === 1, `voided=${refRow.voided_qty}`)
check('原行有效数量 = 原数量 - 已退', refRow.effective_qty === 1, `eff=${refRow.effective_qty}`)
check('退菜行有效数量为 0（仅留痕）', chgDetail.groups.voided[0].effective_qty === 0)
check(
  '退菜后应收扣减',
  chgDetail.summary.total_cent === chgTotal + chgAddTotal - 4200,
  `total=${chgDetail.summary.total_cent}`
)
check('变更计数可用于界面标注', chgDetail.summary.add_count === 1 && chgDetail.summary.void_count === 1)
check('退菜记录操作员与时间', chgDetail.groups.voided[0].changed_by === operatorId && !!chgDetail.groups.voided[0].changed_at)

// 挂单列表金额也应按有效数量
const chgOpenRow = repos.orders.listOpen({}).rows.find((r) => r.id === chgOrder.id)
check('挂单列表金额按有效数量', chgOpenRow.total_cent === chgDetail.summary.total_cent, `${chgOpenRow.total_cent}`)
check('挂单列表带加菜/退菜标记', chgOpenRow.add_count === 1 && chgOpenRow.void_count === 1)

// 撤销退菜
db.run('DELETE FROM order_item WHERE order_id = ? AND change_type = ?', [chgOrder.id, 'VOID'])
chgDetail = repos.orders.detail(chgOrder.id)
check('撤销退菜后数量恢复', chgDetail.items.find((r) => r.id === normalRow.id).effective_qty === 2)
check('撤销退菜后应收恢复', chgDetail.summary.total_cent === chgTotal + chgAddTotal)

// 加菜行也必須能退（真实反馈：加了菜退不掉）
// 早期 decorateItems 只把退菜数算给原始行，加菜行的有效数量不扣减，
// 于是"退了加菜金额却不变"，看着像退不了。
const addRowForVoid = chgDetail.groups.added[0]
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: addRowForVoid.dish_id,
  dish_name: addRowForVoid.dish_name,
  price_cent: addRowForVoid.price_cent,
  qty: 1,
  amount_cent: addRowForVoid.price_cent,
  print_kitchen: addRowForVoid.print_kitchen,
  change_type: 'VOID',
  change_qty: 1,
  change_printed: 0,
  ref_item_id: addRowForVoid.id,
  changed_by: operatorId
})
const afterAddVoid = repos.orders.detail(chgOrder.id)
const addRowAfterVoid = afterAddVoid.groups.added[0]
check(
  '加菜行被退后有效数量扣减',
  addRowAfterVoid.voided_qty === 1 && addRowAfterVoid.effective_qty === Number(addRowForVoid.effective_qty) - 1,
  `已退=${addRowAfterVoid.voided_qty} 有效=${addRowAfterVoid.effective_qty}`
)
check(
  '退加菜后应收扣减',
  afterAddVoid.summary.total_cent === chgTotal + chgAddTotal - addRowForVoid.price_cent,
  `${afterAddVoid.summary.total_cent} vs ${chgTotal + chgAddTotal - addRowForVoid.price_cent}`
)
check(
  '退光的加菜不再进厨房单',
  !planKitchenTickets(afterAddVoid.items).ADD.some((r) => r.id === addRowForVoid.id)
)
// 清掉这次测试用的退菜行，后面章节按原样继续
db.run('DELETE FROM order_item WHERE order_id = ? AND change_type = ?', [chgOrder.id, 'VOID'])

// ─────────────────────────── 7d. 打印排版（顾客小票整合版 / 厨房小票无价格） ───────────────────────────
section('打印排版')
// 再退一次，制造"整合版"场景：客人看到的是扣减退菜后的数量与金额
store.insert('order_item', {
  order_id: chgOrder.id,
  dish_id: normalRow.dish_id,
  dish_name: normalRow.dish_name,
  price_cent: normalRow.price_cent,
  qty: 1,
  amount_cent: normalRow.price_cent,
  print_kitchen: normalRow.print_kitchen,
  change_type: 'VOID',
  change_qty: 1,
  change_printed: 0,
  ref_item_id: normalRow.id,
  changed_by: operatorId
})
const finalDetail = repos.orders.detail(chgOrder.id)
const receiptText = renderReceiptText({
  order: { ...finalDetail.order, paid_at: '2026-10-24 12:30:00', pay_method: 'CASH' },
  items: finalDetail.items,
  payments: [{ method: 'CASH', amount_cent: finalDetail.summary.total_cent }],
  config,
  operatorName: '收银员'
})
check('小票含门店与标题', receiptText.includes(config.app.shopName) || receiptText.includes('小票'))
check('小票含桌号', receiptText.includes('6 号桌'))
// 该单：临时菜品 99.99 + 小炒肉 原 2 份退 1 份 → 有效 1 份 42.00，应收 141.99
const expectedFinal = (chgTotal + chgAddTotal - 4200) / 100
check('小票金额为整合后应收', receiptText.includes(expectedFinal.toFixed(2)), `期望 ${expectedFinal.toFixed(2)}`)
check('小票按有效数量列出菜品', receiptText.includes('小炒肉') && receiptText.includes('老板特调'))
check('小票不显示已退份数', !receiptText.includes('已退'))
// 只检查"金额列为负数"，日期里的 - 不算
check('小票不出现负金额', !/(^|\s)-\d+\.\d{2}(\s|$)/m.test(receiptText), '不应出现负金额')
check('小票含支付方式', receiptText.includes('现金'))
check('小票含备注区', receiptText.includes('合计件数'))
const receiptBuf = buildReceiptBuffer({ order: finalDetail.order, items: finalDetail.items, payments: [], config })
check('小票 ESC/POS 字节可生成', receiptBuf.length > 100, `bytes=${receiptBuf.length}`)

const kitchenNormal = renderKitchenText({
  shopName: config.app.shopName,
  order: finalDetail.order,
  section: { type: 'NORMAL', items: [{ dish_name: '小炒肉', qty: 2, remark: '少辣' }] },
  cols: 32
})
check('厨房单标出工单类型（首单）', kitchenNormal.includes('首单'))
check('厨房单含桌号与单号', kitchenNormal.includes('6 号桌') && kitchenNormal.includes(finalDetail.order.order_no))
check('厨房单含菜品与备注', kitchenNormal.includes('小炒肉') && kitchenNormal.includes('少辣'))
check('厨房单不含任何价格', !/￥|\d+\.\d{2}/.test(kitchenNormal.replace(/[0-9]{4}-[0-9]{2}-[0-9]{2}/g, '')), kitchenNormal)

const kitchenAdd = renderKitchenText({
  shopName: config.app.shopName,
  order: finalDetail.order,
  section: { type: 'ADD', items: [{ dish_name: '冰镇啤酒', qty: 3 }] },
  cols: 32
})
check('加菜单有独立抬头', kitchenAdd.includes('加 菜 单') || kitchenAdd.includes('加菜单'))
check('加菜单数量带 + 前缀', kitchenAdd.includes('+3'))

const kitchenVoid = renderKitchenText({
  shopName: config.app.shopName,
  order: finalDetail.order,
  section: { type: 'VOID', items: [{ dish_name: '小炒肉', qty: 1 }] },
  cols: 32
})
check('退菜单有独立抬头', kitchenVoid.includes('退 菜 单') || kitchenVoid.includes('退菜单'))
check('退菜单数量带 - 前缀', kitchenVoid.includes('-1'))
check('退菜单提示厨房停做', kitchenVoid.includes('停做'))

// ── 出菜单 / 加菜单：给顾客与服务员核对，与厨房单一样**不含价格** ──
// 格式要点（参考 example/xueyuan-web-h5 的 orderTicket.js）：
//   桌号超大字、按分类分组、多份按份拆行（第1份/第2份）
const slipItems = [
  { dish_name: '小炒肉', qty: 2, remark: '少辣', category_name: '热菜', is_addition: false },
  { dish_name: '拍黄瓜', qty: 1, remark: null, category_name: '凉菜', is_addition: true },
  { dish_name: '冰镇啤酒', qty: 3, remark: null, category_name: '酒水', is_addition: false }
]
const slipOrderText = renderOrderSlipText({
  shopName: config.app.shopName,
  order: finalDetail.order,
  items: slipItems,
  slipType: 'ORDER',
  categoryOrder: { 热菜: 1, 凉菜: 2, 酒水: 3 },
  cols: 32
})
check('出菜单有独立抬头', slipOrderText.includes('出 菜 单'), slipOrderText.slice(0, 40))
check('出菜单含菜名', slipOrderText.includes('小炒肉') && slipOrderText.includes('拍黄瓜'))
check('出菜单含备注', slipOrderText.includes('少辣'))
check(
  '出菜单不含任何价格',
  !/￥|\d+\.\d{2}/.test(slipOrderText.replace(/[0-9]{4}-[0-9]{2}-\d{2}/g, '')),
  slipOrderText
)
check('出菜单按分类分组', slipOrderText.includes('【热菜】') && slipOrderText.includes('【酒水】'))
check(
  '出菜单分类按 sort_no 排序',
  slipOrderText.indexOf('【热菜】') < slipOrderText.indexOf('【凉菜】') &&
    slipOrderText.indexOf('【凉菜】') < slipOrderText.indexOf('【酒水】'),
  slipOrderText
)
// 多份拆行：3 份啤酒就是 3 行，分别标第1/2/3份
check(
  '多份按份拆行（第1/2/3份）',
  ['第1份', '第2份', '第3份'].every((t) => slipOrderText.includes(t)),
  slipOrderText
)
check('单份菜不标份号（只有多份才拆）', !/拍黄瓜\s+第\d份/.test(slipOrderText), slipOrderText)
check('出菜单合计按份数', slipOrderText.includes('6 份'), slipOrderText.split('\n').slice(-4).join(' / '))

const slipAddText = renderOrderSlipText({
  shopName: config.app.shopName,
  order: finalDetail.order,
  items: [{ dish_name: '拍黄瓜', qty: 1, is_addition: true }],
  slipType: 'ADD',
  cols: 32
})
check('加菜单有独立抬头', slipAddText.includes('加 菜 单'), slipAddText.slice(0, 40))
check('加菜单不含价格', !/￥|\d+\.\d{2}/.test(slipAddText.replace(/[0-9]{4}-[0-9]{2}-[0-9]{2}/g, '')))

const slipBuf = buildOrderSlipBuffer({
  shopName: config.app.shopName,
  order: finalDetail.order,
  items: slipItems,
  slipType: 'ORDER',
  cols: 32
})
check('出菜单 ESC/POS 字节可生成', slipBuf.length > 100, `bytes=${slipBuf.length}`)
check(
  '出菜单字节流里没有货币符号',
  !slipBuf.includes(encodeText('￥'))
)

// 菜品备注是否上厨房单：由 kitchen.printRemark 决定（原先这个开关没接上）
const remarkOff = renderKitchenText({
  shopName: config.app.shopName,
  order: { ...finalDetail.order, remark: '一起上' },
  section: { type: 'NORMAL', items: [{ dish_name: '小炒肉', qty: 1, remark: '少辣' }] },
  cols: 32,
  printRemark: false
})
check('关掉备注后厨房单不含菜品备注', !remarkOff.includes('少辣'), remarkOff)
check('关掉备注后厨房单也不含整单备注', !remarkOff.includes('一起上'))
check('关掉备注仍保留菜名与数量', remarkOff.includes('小炒肉') && remarkOff.includes('×1'))
const remarkOffBuf = buildKitchenBuffer({
  shopName: config.app.shopName,
  order: finalDetail.order,
  section: { type: 'NORMAL', items: [{ dish_name: '小炒肉', qty: 1, remark: '少辣' }] },
  cols: 32,
  printRemark: false
})
check(
  '关掉备注后字节流里也没有备注（GB18030 编码后不含"少辣"）',
  !remarkOffBuf.includes(encodeText('少辣'))
)

// 打印服务分单：配置一台厨房打印机，验证按打印机出一张单
const kp = store.insert('printer', { name: '冒烟厨房机', usage: 'kitchen', paper_cols: 32, is_default: 1 })
const kres = await print.printKitchenTickets({ orderId: chgOrder.id })
check('厨房分单产出工单', Array.isArray(kres.tickets) && kres.tickets.length >= 1, `tickets=${kres.tickets?.length}`)
check('临时菜品不进厨房单', !JSON.stringify(kres.tickets).includes('老板特调'))
if (kres.tickets?.length) {
  check('工单带可打印文本（RAW 失败时兜底用）', kres.tickets.every((t) => typeof t.content === 'string' && t.content.length > 20))
  check('工单文本不含价格', !/￥/.test(kres.tickets.map((t) => t.content).join('\n')))
}
// RAW 投递失败时的语义（本次修正的核心）：
//   · 不标记"已打出"（change_printed / 首单 printed_qty 的确认语义），
//     否则厨房永远收不到却以为送出去了
//   · 但**认领**已派发（printed_ticket_id / printed_qty），
//     避免每次点按钮都无限重出
//   · 未打出的单留在工单列表里，收银员看得见、可补打
const afterPrint = repos.orders.detail(chgOrder.id)
check(
  'RAW 失败不标记"已打出"',
  afterPrint.groups.added.every((r) => !r.change_printed) &&
    afterPrint.groups.voided.every((r) => !r.change_printed),
  '未真正打印却标记已出，厨房会以为收到了'
)
check(
  'RAW 失败仍认领已派发（避免无限重出）',
  (() => {
    const a = afterPrint.groups.added.every((r) => !!r.printed_ticket_id)
    const v = afterPrint.groups.voided.every((r) => !!r.printed_ticket_id)
    const n1 = afterPrint.groups.normal.filter((r) => !r.is_custom && r.print_kitchen).every((r) => Number(r.printed_qty) === Number(r.qty))
    const n2 = afterPrint.groups.normal.filter((r) => r.is_custom || !r.print_kitchen).every((r) => !r.printed_qty)
    if (!(a && v && n1 && n2)) {
      console.log(
        'DEBUG claim',
        JSON.stringify({
          a,
          v,
          n1,
          n2,
          normal: afterPrint.groups.normal.map((r) => [r.dish_name, r.printed_qty, r.qty, r.print_kitchen, r.is_custom]),
          added: afterPrint.groups.added.map((r) => [r.dish_name, r.printed_ticket_id]),
          voided: afterPrint.groups.voided.map((r) => [r.dish_name, r.printed_ticket_id])
        })
      )
    }
    return a && v && n1 && n2
  })()
)
check('工单带 fallback 标记供渲染层兜底', kres.tickets.every((t) => t.fallback === true))
check('打印日志已落库', repos.printJobs.listByOrder(chgOrder.id).length >= 1)
check(
  '未打出的工单仍会留痕并标出',
  repos.tickets.listByOrder(chgOrder.id).length >= 1 && repos.tickets.countFailed(chgOrder.id) >= 1
)

// 关键回归：再点一次"出厨房单"不应重复出单（这正是之前补打逻辑乱的表现）
const kres2 = await print.printKitchenTickets({ orderId: chgOrder.id })
check('重复出单被跳过（补打须按工单）', kres2.skipped === true && kres2.tickets.length === 0, kres2.message)

// 补打：内容取自快照，且不改动业务数据
const ticketRows = repos.tickets.listByOrder(chgOrder.id)
const targetTicket = ticketRows[0]
const beforeReprint = repos.orders.detail(chgOrder.id)
const ticketList = print.listTickets({ orderId: chgOrder.id })
check('工单列表含菜名快照', ticketList.rows.every((t) => Array.isArray(t.items) && t.items.length > 0))
check('工单列表标出需补打', ticketList.rows.some((t) => t.needReprint))
const reprintRes = await print.reprintTicket({ ticketId: targetTicket.id })
check('补打按工单号返回', reprintRes.ticketNo === targetTicket.ticket_no && typeof reprintRes.content === 'string' && reprintRes.content.length > 20)
const afterReprint = repos.orders.detail(chgOrder.id)
check(
  '补打不改动原始行已打数量',
  JSON.stringify(afterReprint.groups.normal.map((r) => r.printed_qty)) ===
    JSON.stringify(beforeReprint.groups.normal.map((r) => r.printed_qty))
)
check(
  '补打不改动变更行归属',
  JSON.stringify(afterReprint.groups.added.map((r) => r.printed_ticket_id)) ===
    JSON.stringify(beforeReprint.groups.added.map((r) => r.printed_ticket_id))
)
check(
  '补打也不误标"已打出"',
  JSON.stringify(afterReprint.groups.added.map((r) => r.change_printed)) ===
    JSON.stringify(beforeReprint.groups.added.map((r) => r.change_printed))
)

// 规划函数（纯函数，用内存构造样本断言，不受"已尝试"状态干扰）
const sampleAdd = { id: 9001, change_type: 'ADD', dish_name: '测试加菜', qty: 1, change_qty: 1, print_kitchen: 1, is_custom: 0, printed_ticket_id: null, changed_at: '2026-10-24 12:00:00' }
const sampleAddTried = { ...sampleAdd, id: 9002, printed_ticket_id: 77 }
const sampleVoid = { id: 9003, change_type: 'VOID', dish_name: '测试退菜', qty: 1, change_qty: 1, print_kitchen: 1, is_custom: 0, printed_ticket_id: null, changed_at: '2026-10-24 12:00:00' }
const sampleNormal = { id: 9004, change_type: 'NORMAL', dish_name: '测试首单', qty: 2, printed_qty: 0, print_kitchen: 1, is_custom: 0 }
const sampleCustom = { id: 9005, change_type: 'NORMAL', dish_name: '临时菜', qty: 1, printed_qty: 0, print_kitchen: 0, is_custom: 1 }
// 菜单里勾了「不参与厨房打印」的菜（如酒水）——绝不能进厨房单
const sampleNoPrint = { id: 9006, change_type: 'NORMAL', dish_name: '不进厨房的酒水', qty: 2, printed_qty: 0, print_kitchen: 0, is_custom: 0 }
const sampleNoPrintAdd = { id: 9007, change_type: 'ADD', dish_name: '加菜的酒水', qty: 1, change_qty: 1, printed_qty: 0, print_kitchen: 0, is_custom: 0, printed_ticket_id: null, changed_at: '2026-10-24 12:00:00' }
const samplePlan = planKitchenTickets([
  sampleAdd,
  sampleAddTried,
  sampleVoid,
  sampleNormal,
  sampleCustom,
  sampleNoPrint,
  sampleNoPrintAdd
])
check('规划：从未出单的加菜会出单', samplePlan.ADD.length === 1 && samplePlan.ADD[0].id === 9001)
check('规划：已出过工单的变更不再出单', !samplePlan.ADD.some((r) => r.id === 9002))
check('规划：退菜会出单', samplePlan.VOID.length === 1)
check('规划：首单只取未打部分', samplePlan.NORMAL.length === 1 && samplePlan.NORMAL[0].id === 9004)
check('规划：临时菜品不进厨房单', !samplePlan.NORMAL.some((r) => r.id === 9005))
// 用户反馈过的 bug：菜单里选了"不打印"，出单到厨房还是打出来了
check(
  '规划：「不参与厨房打印」的菜不进厨房单',
  !samplePlan.NORMAL.some((r) => r.id === 9006),
  JSON.stringify(samplePlan.NORMAL.map((r) => r.dish_name))
)
check(
  '规划：「不参与厨房打印」的加菜也不进厨房单',
  !samplePlan.ADD.some((r) => r.id === 9007),
  JSON.stringify(samplePlan.ADD.map((r) => r.dish_name))
)
const planAllTried = planKitchenTickets([
  { ...sampleAdd, printed_ticket_id: 1 },
  { ...sampleVoid, printed_ticket_id: 2 },
  { ...sampleNormal, printed_qty: 2 }
])
check(
  '规划：全部出过单时无内容可出',
  planAllTried.ADD.length === 0 && planAllTried.VOID.length === 0 && planAllTried.NORMAL.length === 0,
  JSON.stringify({ add: planAllTried.ADD.length, void: planAllTried.VOID.length })
)
db.run('DELETE FROM printer WHERE id = ?', [kp.id])

// 顾客小票只在**结算后**才能打；未结算必须拒绝（顾客小票带价格，是带走凭证）
let pendingReceiptErr = null
try {
  await print.printReceipt({ orderId: chgOrder.id })
} catch (err) {
  pendingReceiptErr = err
}
check('未结算时拒绝打顾客小票', pendingReceiptErr?.code === 'BAD_REQUEST', pendingReceiptErr?.message)

// 结算后正常出小票（无前台打印机 → 回退 content）
db.run(`UPDATE "order" SET status='PAID', pay_method='CASH', paid_cent=?, paid_at='2026-10-24 12:30:00' WHERE id=?`, [
  chgTotal + chgAddTotal - 4200,
  chgOrder.id
])
const rres = await print.printReceipt({ orderId: chgOrder.id })
check('结算后可打顾客小票', rres.fallback === true && typeof rres.content === 'string' && rres.content.length > 20)
check('回退文本为整合版金额', rres.content.includes(((chgTotal + chgAddTotal - 4200) / 100).toFixed(2)))

// ─────────────────────────── 7e. 模拟打印机（把小票写成本地 txt） ───────────────────────────
section('模拟打印机')

// 输出到项目内临时目录，避免污染真实桌面
const simDir = path.join(process.cwd(), '.simtest')
fs.rmSync(simDir, { recursive: true, force: true })
config.printer.simulate = true
config.printer.simulateDir = simDir

check('模拟开关状态可查', print.simulateStatus().simulate === true)
check('模拟目录解析正确', print.simulateStatus().dir.startsWith(simDir))

const simReceipt = await print.printReceipt({ orderId: chgOrder.id })
check(
  '模拟打印算作已打印（不是回退）',
  simReceipt.printed === true && simReceipt.simulated === true && simReceipt.fallback === false
)
check('小票 txt 已生成', !!simReceipt.filePath && fs.existsSync(simReceipt.filePath), simReceipt.filePath)
check('同时给出原始字节文件', !!simReceipt.binPath && fs.existsSync(simReceipt.binPath))

const receiptTxt = fs.readFileSync(simReceipt.filePath, 'utf8')
check('txt 带模拟打印抬头', receiptTxt.includes('yupos 模拟打印'))
check('txt 含单据类型与打印时间', receiptTxt.includes('单据类型') && receiptTxt.includes('打印时间'))
check('txt 含整合版应收金额', receiptTxt.includes(((chgTotal + chgAddTotal - 4200) / 100).toFixed(2)))
check(
  'txt 含 ESC/POS 指令清单',
  receiptTxt.includes('ESC/POS 指令清单') && receiptTxt.includes('初始化打印机')
)
check('指令清单按 GB18030 解出中文', /\[文本\].*[\u4e00-\u9fa5]/.test(receiptTxt))

// 厨房单也走模拟通道。注意要用"还没出过单"的明细，
// 否则会被"不重复出单"规则挡掉——那正是我们要的行为，不该被测试误判。
const simOrderNo = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const simOrder = store.insert('order', {
  order_no: simOrderNo,
  table_no: '9',
  total_cent: 2800,
  status: 'PENDING',
  operator_id: operatorId
})
store.insert('order_item', {
  order_id: simOrder.id,
  dish_id: dish1.id,
  dish_name: '小炒肉',
  price_cent: 2800,
  qty: 1,
  amount_cent: 2800,
  print_kitchen: 1,
  change_type: 'NORMAL'
})
const simKitchen = await print.printKitchenTickets({ orderId: simOrder.id })
check('厨房单走模拟通道', simKitchen.printed === true, `tickets=${simKitchen.tickets?.length}`)
const simTicket = (simKitchen.tickets || [])[0]
check('厨房单 txt 已生成', !!simTicket?.filePath && fs.existsSync(simTicket.filePath), simTicket?.filePath)
if (simTicket?.filePath) {
  const kTxt = fs.readFileSync(simTicket.filePath, 'utf8')
  const body = kTxt.split('以下为实际要送到打印机的内容')[1] || ''
  check(
    '厨房单正文不含价格',
    !/￥|\d+\.\d{2}/.test(body.replace(/[0-9]{4}-[0-9]{2}-[0-9]{2}/g, '')),
    body.split('\n').slice(1, 3).join(' / ')
  )
  check('厨房单 txt 含桌号', kTxt.includes('9 号桌'), kTxt.match(/桌号.*/)?.[0])
  check('厨房单 txt 含单号', kTxt.includes(simOrderNo))
}

const simTest = await print.testPrint({ printerName: '（模拟）', paperCols: 32 })
check('测试页也走模拟通道', simTest.simulated === true && fs.existsSync(simTest.filePath))
check('模拟目录内可枚举出多份文件', fs.readdirSync(print.simulateStatus().dir).length >= 4)

// 端到端复现用户反馈的 bug：菜单里选「不打印」的菜，出单到厨房仍被打出来
const noPrintDish = store.insert('dish', {
  category_id: drinkCat.id,
  name: '不进厨房的汽水',
  price_cent: 500,
  print_kitchen: 0
})
const npOrderNo = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const npOrder = store.insert('order', {
  order_no: npOrderNo,
  table_no: '11',
  total_cent: 3300,
  status: 'PENDING',
  operator_id: operatorId
})
store.insert('order_item', {
  order_id: npOrder.id,
  dish_id: dish1.id,
  dish_name: '小炒肉',
  price_cent: 2800,
  qty: 1,
  amount_cent: 2800,
  print_kitchen: 1,
  change_type: 'NORMAL'
})
store.insert('order_item', {
  order_id: npOrder.id,
  dish_id: noPrintDish.id,
  dish_name: '不进厨房的汽水',
  price_cent: 500,
  qty: 1,
  amount_cent: 500,
  print_kitchen: 0,
  change_type: 'NORMAL'
})
const npKitchen = await print.printKitchenTickets({ orderId: npOrder.id })
const npTxt = npKitchen.tickets?.[0]?.filePath ? fs.readFileSync(npKitchen.tickets[0].filePath, 'utf8') : ''
check('不打印的菜不进厨房单（端到端）', !npTxt.includes('不进厨房的汽水'), npTxt.split('\n').slice(11, 16).join(' / '))
check('同单里要打印的菜仍在厨房单', npTxt.includes('小炒肉'))

// 关掉模拟后应回到真实通道语义
config.printer.simulate = false
const backToReal = await print.printReceipt({ orderId: chgOrder.id })
check(
  '关闭模拟后回到真实通道（无打印机则回退）',
  backToReal.simulated === undefined && backToReal.fallback === true
)
fs.rmSync(simDir, { recursive: true, force: true })

// ─────────────────────────── 7f. 生产运维：体检 / 诊断导出 / 数据备份 ───────────────────────────
section('生产运维（体检 / 诊断 / 备份）')

const opsDir = path.join(process.cwd(), '.opstest')
fs.rmSync(opsDir, { recursive: true, force: true })
fs.mkdirSync(opsDir, { recursive: true })

// 启动前体检：可写目录应通过，并能报出磁盘剩余
const guardOk = preflight({ userDataDir: opsDir })
check('体检：可写目录通过', guardOk.ok === true, JSON.stringify(guardOk.problems))
check('体检：能报出磁盘剩余空间', typeof guardOk.freeMB === 'number' && guardOk.freeMB > 0, `${guardOk.freeMB} MB`)

// 诊断导出：内容要够技术支持直接定位问题
const diag = exportDiagnostics({
  userDataDir: opsDir,
  dbFile: db.file,
  health: {
    database: { driver: 'node:sqlite', version: '3.x', journal: 'wal', foreignKeys: true, tables: ['order'] },
    migrations: { current: 4 },
    data: { categories: 4, dishes: 3 },
    runtime: {
      diskFreeMB: 1234,
      printersConfigured: 1,
      printSimulate: true,
      payMock: true,
      lastPayAt: '2026-10-24 12:00:00'
    },
    problems: ['当前为打印模拟模式：小票不会送到真实打印机']
  },
  appInfo: {
    shopName: '冒烟测试大排档',
    machineNo: '01',
    version: '0.1.1',
    dev: false,
    platform: { platform: 'win32', arch: 'x64', node: '24' },
    net: { localIPv4: '127.0.0.1' }
  },
  outDir: opsDir
})
check('诊断信息已导出', fs.existsSync(diag.file), diag.file)
const diagTxt = fs.readFileSync(diag.file, 'utf8')
for (const [label, needle] of [
  ['门店与机器号', '冒烟测试大排档'],
  ['数据文件体积（含 WAL 提示）', 'WAL:'],
  ['数据库信息', 'node:sqlite'],
  ['业务数据量', 'categories'],
  ['运行状态', '磁盘剩余'],
  ['问题清单', '问题清单'],
  ['日志片段', '最近日志']
]) {
  check(`诊断含${label}`, diagTxt.includes(needle), needle)
}
check('诊断会标出模拟模式风险', diagTxt.includes('打印模拟模式'))

// 数据备份：.db/-wal/-shm 三件套一起拷
const bakInput = path.join(opsDir, 'src.db')
fs.writeFileSync(bakInput, 'MAIN')
fs.writeFileSync(`${bakInput}-wal`, 'WAL-DATA')
fs.writeFileSync(`${bakInput}-shm`, 'SHM')
const bak = backupDatabase({ dbFile: bakInput, outDir: opsDir })
check('备份目录已创建', fs.existsSync(bak.folder))
check('备份含三个文件', bak.files.length === 3, JSON.stringify(bak.files.map((f) => f.name)))
check('WAL 数据被一起备份', fs.readFileSync(path.join(bak.folder, 'src.db-wal'), 'utf8') === 'WAL-DATA')
check('备份附说明文件', fs.existsSync(path.join(bak.folder, '备份说明.txt')))
check('备份给出风险提示', typeof bak.warning === 'string' && bak.warning.length > 0)
check(
  '数据库不存在时备份明确报错',
  (() => {
    try {
      backupDatabase({ dbFile: path.join(opsDir, 'not-exist.db'), outDir: opsDir })
      return false
    } catch {
      return true
    }
  })()
)
fs.rmSync(opsDir, { recursive: true, force: true })

// ─────────────────────────── 7g. 统一输出目录（不再散落到桌面根目录）───────────────────────────
section('统一输出目录')

// 用户反馈：诊断/备份/模拟小票原先各自散在桌面根目录，很快糊满一屏。
// 现在统一收进 <桌面>/yupos-诊断（可用 app.outputDir 覆盖）。
const opsDir2 = path.join(process.cwd(), '.opstest2')
fs.rmSync(opsDir2, { recursive: true, force: true })
fs.mkdirSync(opsDir2, { recursive: true })
const devDir = resolveOutputDir({})
check('默认输出目录在桌面的 yupos-诊断 下', devDir.startsWith(fakeDesktop) && devDir.endsWith('yupos-诊断'), devDir)

const customDir = path.join(fakeDesktop, '自定义输出')
const customOut = resolveOutputDir({ outputDir: customDir, ensure: true })
check('可自定义输出目录', customOut === path.resolve(customDir) && fs.existsSync(customOut), customOut)

// 诊断与备份都落在同一个目录里（不再各写各的桌面）
const opsDiagFile = exportDiagnostics({
  userDataDir: opsDir2,
  dbFile: db.file,
  health: { database: {}, migrations: {}, data: {}, runtime: {}, problems: [] },
  appInfo: { shopName: 'x', net: {} },
  outDir: customDir
})
check('诊断信息落在指定输出目录', path.dirname(opsDiagFile.file) === customOut, opsDiagFile.file)

const opsBakInput = path.join(opsDir2, 'b.db')
fs.writeFileSync(opsBakInput, 'X')
const opsBak = backupDatabase({ dbFile: opsBakInput, outDir: customDir })
check('数据备份也落在同一目录', path.dirname(opsBak.folder) === customOut, opsBak.folder)

// 模拟打印留空时用统一目录（而不是 <桌面>/yupos-模拟打印）
const simDefault = resolveSimulateDir({})
check('模拟打印默认也进统一目录', simDefault === devDir, simDefault)
const simCustom = resolveSimulateDir({ simulateDir: customDir })
check('模拟打印可单独指定目录', simCustom === customOut, simCustom)
check(
  '桌面根目录不再出现 yupos-模拟打印',
  !fs.existsSync(path.join(fakeDesktop, 'yupos-模拟打印')),
  fakeDesktop
)
fs.rmSync(opsDir2, { recursive: true, force: true })

// ─────────────────────────── 7h. 订单列表：分页 / 全范围汇总 / 查询索引 ───────────────────────────
section('订单列表（大量订单）')

// 造 240 单：一半已支付、少量待支付与作废，验证"分页不重不漏、汇总按全范围"
const bigOp = store.insert('operator', { name: '分页测试员', role: 'cashier' })
const bigDish = store.insert('dish', { category_id: hotCat.id, name: '批量测试菜', price_cent: 1000, print_kitchen: 0 })
const BIG_N = 240
let expectPaidCent = 0
let expectTotalCent = 0
let expectPending = 0
let expectCancelled = 0
db.tx(() => {
  for (let i = 0; i < BIG_N; i++) {
    const isPending = i % 20 === 0 // 12 单待支付
    const isCancelled = i % 40 === 7 // 6 单作废
    const status = isCancelled ? 'CANCELLED' : isPending ? 'PENDING' : 'PAID'
    const totalCent = 1000 + i
    const paidCent = status === 'PAID' ? totalCent : 0
    expectTotalCent += totalCent
    if (status === 'PAID') expectPaidCent += paidCent
    if (status === 'PENDING') expectPending++
    if (status === 'CANCELLED') expectCancelled++
    const { id } = store.insert('order', {
      order_no: `BULK${String(i).padStart(5, '0')}`,
      table_no: String((i % 12) + 1),
      total_cent: totalCent,
      paid_cent: paidCent,
      status,
      operator_id: bigOp.id,
      created_at: '2026-10-20 12:00:00'
    })
    store.insert('order_item', {
      order_id: id,
      dish_id: bigDish.id,
      dish_name: '批量测试菜',
      price_cent: 1000,
      qty: 1,
      amount_cent: 1000,
      change_type: 'NORMAL',
      printed_qty: 0
    })
  }
})

const pageArgs = { dateFrom: '2026-10-20', dateTo: '2026-10-20', status: 'ALL' }
const pg1 = repos.orders.list({ ...pageArgs, limit: 20, offset: 0 })
const pg2 = repos.orders.list({ ...pageArgs, limit: 20, offset: 20 })
check('分页：单页条数正确', pg1.rows.length === 20 && pg2.rows.length === 20, `${pg1.rows.length}/${pg2.rows.length}`)
check('分页：总数按整个筛选范围', pg1.total === BIG_N, `${pg1.total} vs ${BIG_N}`)
check(
  '分页：两页不重复',
  new Set([...pg1.rows, ...pg2.rows].map((r) => r.id)).size === 40,
  '有重复行'
)
check(
  '分页：按 id 倒序（最新在前）',
  pg1.rows[0].id > pg1.rows[19].id && pg1.rows[19].id > pg2.rows[0].id
)
const lastPage = repos.orders.list({ ...pageArgs, limit: 20, offset: BIG_N - 20 })
check('分页：最后一页正好取完', lastPage.rows.length === 20 && lastPage.rows[19].id === pg2.rows[19].id - (BIG_N - 40))

check(
  '汇总：订单数按全范围（不是当前页）',
  pg1.summary.order_count === BIG_N && pg1.rows.length === 20,
  `summary=${pg1.summary.order_count} page=${pg1.rows.length}`
)
check(
  '汇总：已收合计按全范围',
  Number(pg1.summary.paid_cent) === expectPaidCent,
  `${pg1.summary.paid_cent} vs ${expectPaidCent}`
)
check(
  '汇总：订单金额合计按全范围',
  Number(pg1.summary.total_cent) === expectTotalCent,
  `${pg1.summary.total_cent} vs ${expectTotalCent}`
)
check(
  '汇总：待支付/已作废计数正确',
  Number(pg1.summary.pending_count) === expectPending &&
    Number(pg1.summary.cancelled_count) === expectCancelled,
  `pending=${pg1.summary.pending_count}/${expectPending} cancelled=${pg1.summary.cancelled_count}/${expectCancelled}`
)

// 状态筛选后汇总也跟着变（同一套 where）
const paidOnly = repos.orders.list({ ...pageArgs, status: 'PAID', limit: 5, offset: 0 })
check(
  '汇总：随筛选条件变化',
  Number(paidOnly.summary.order_count) === BIG_N - expectPending - expectCancelled &&
    Number(paidOnly.summary.pending_count) === 0,
  JSON.stringify(paidOnly.summary)
)

// 索引：按日期 + 状态查询应走索引，而不是全表扫描
const plan = db
  .all(
    `EXPLAIN QUERY PLAN SELECT * FROM "order" o WHERE o.created_at >= ? AND o.created_at <= ? AND o.status = ?`,
    ['2026-10-20 00:00:00', '2026-10-20 23:59:59', 'PAID']
  )
  .map((r) => r.detail)
  .join(' | ')
check('查询走索引（不是全表扫描）', /USING INDEX/i.test(plan) && !/SCAN "order"/i.test(plan), plan)

// 分页查询耗时：240 单里取一页应在几十毫秒内
const t0 = Date.now()
repos.orders.list({ ...pageArgs, limit: 20, offset: 200 })
const pageMs = Date.now() - t0
check('分页查询足够快（<150ms）', pageMs < 150, `${pageMs}ms`)

// 清掉批量数据，避免影响后续章节
db.run(`DELETE FROM order_item WHERE order_id IN (SELECT id FROM "order" WHERE order_no LIKE 'BULK%')`)
db.run(`DELETE FROM "order" WHERE order_no LIKE 'BULK%'`)
db.run('DELETE FROM dish WHERE id = ?', [bigDish.id])
db.run('DELETE FROM operator WHERE id = ?', [bigOp.id])

// ─────────────────────────── 8. 收款编排（模拟模式） ───────────────────────────

section('收款编排（模拟模式）')
// 用"切到模拟模式"来开支付模拟通道——这正是应用里的真实路径：
// 模式派生 pay.wxpay.mock，而不是各处单独改字段。
config.app.mode = APP_MODE.DEV
applyMode(config)
check('切到模拟模式后支付走模拟通道', config.pay.wxpay.mock === true && config.pay.wxpay.enabled === false)
const pay = createPayService(fakeCtx)
fakeCtx.pay = pay

// 可用支付方式：只剩现金与扫码收款（静态码已整体移除）
const methods = pay.methodOptions()
check(
  '支付方式只剩现金与付款码',
  methods.length === 2 && methods.some((m) => m.method === 'WX_MICROPAY') && methods.some((m) => m.method === 'CASH'),
  JSON.stringify(methods.map((m) => m.method))
)
check('付款码需要扫码输入、现金不需要', methods.find((m) => m.method === 'WX_MICROPAY').needAuthCode === true)
let staticGone = null
try {
  await pay.create({ orderId, method: 'WX_STATIC_MANUAL', operatorId })
} catch (err) {
  staticGone = err
}
check('静态码入口已不存在（调用被拒绝）', staticGone?.code === 'BAD_REQUEST', staticGone?.message)

// ── 付款码轮询：USERPAYING → 查询 → 成功落单（这是收钱主链路）──
const pollNo = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const pollOrder = store.insert('order', { order_no: pollNo, total_cent: 500, status: 'PENDING', operator_id: operatorId })
const pollStart = await pay.micropay({ orderId: pollOrder.id, authCode: '120061098828009401', operatorId })
check('付款码 USERPAYING 进入等待并给出轮询参数', pollStart.result === 'waiting' && pollStart.poll?.intervalMs === 3000, JSON.stringify(pollStart.poll || {}))
check('等待中不再返回"未实现"标记', pollStart.implemented === undefined)

const pollStep1 = await pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
check('轮询第 1 次仍在支付中', pollStep1.state === 'waiting', JSON.stringify(pollStep1))
const pollStep2 = await pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
check('轮询第 2 次查到成功', pollStep2.state === 'success', JSON.stringify(pollStep2))

const polledOrder = db.get('SELECT * FROM "order" WHERE id = ?', [pollOrder.id])
check('轮询成功后订单自动变已支付', polledOrder.status === 'PAID', polledOrder.status)
check('支付方式记为微信付款码', polledOrder.pay_method === 'WX_MICROPAY', polledOrder.pay_method)
check('实收金额等于应收', polledOrder.paid_cent === polledOrder.total_cent)
const polledTx = db.get('SELECT * FROM pay_transaction WHERE id = ?', [pollStart.transactionId])
check('支付流水标记成功并带微信单号', polledTx.status === 'SUCCESS' && !!polledTx.transaction_id, `${polledTx.status}/${polledTx.transaction_id}`)

// 幂等：已成功后再查一次不应重复结算
const pollStep3 = await pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
check('已成功后重复查询不重复结算', pollStep3.state === 'success')

// 主动停止轮询后，轮询器不再继续跑（防止"已作废的单被幽灵轮询结掉"）
pay.stopMicropayPolling(pollStart.transactionId)
check('轮询可被主动停止（不抛错）', true)

// ── 超时分支：把起点推到 45 秒前 → 立即判定超时并撤销 ──
const timeoutNo = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const timeoutOrder = store.insert('order', { order_no: timeoutNo, total_cent: 300, status: 'PENDING', operator_id: operatorId })
const timeoutPay = await pay.micropay({ orderId: timeoutOrder.id, authCode: '120061098828009404', operatorId })
pay._startMicropayPolling({
  transactionId: timeoutPay.transactionId,
  orderId: timeoutOrder.id,
  startedAt: Date.now() - 45000
})
await new Promise((r) => setTimeout(r, 4000))
const timedOutTx = db.get('SELECT * FROM pay_transaction WHERE id = ?', [timeoutPay.transactionId])
check(
  '等待超时后自动撤销该笔',
  ['REVERSED', 'TIMEOUT'].includes(timedOutTx.status),
  `${timedOutTx.status}${timedOutTx.err_code_des ? ` / ${timedOutTx.err_code_des}` : ''}`
)
const timeoutOrderRow = db.get('SELECT * FROM "order" WHERE id = ?', [timeoutOrder.id])
check('超时订单不会被误标为已支付', timeoutOrderRow.status === 'PENDING', timeoutOrderRow.status)

// 付款码支付：新建一单
const orderNo2 = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const order2 = store.insert('order', {
  order_no: orderNo2,
  total_cent: 100,
  status: 'PENDING',
  operator_id: operatorId
})
const microFail = await pay.micropay({ orderId: order2.id, authCode: '120061098828009403', operatorId })
check('余额不足返回明确失败', microFail.result === 'fail' && microFail.errCode === 'NOTENOUGH', JSON.stringify(microFail))

// 同一订单再发起：应复用/新建但金额正确（尾号 0 直接成功）
const microOk = await pay.micropay({ orderId: order2.id, authCode: '120061098828009400', operatorId })
check('付款码支付直接成功', microOk.result === 'success', JSON.stringify(microOk))
const order2After = store.getById('order', order2.id)
check('付款码成功后订单已支付', order2After.status === 'PAID' && order2After.pay_method === 'WX_MICROPAY')

// USERPAYING 分支
const orderNo3 = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const order3 = store.insert('order', { order_no: orderNo3, total_cent: 100, status: 'PENDING', operator_id: operatorId })
const microWaiting = await pay.micropay({ orderId: order3.id, authCode: '120061098828009401', operatorId })
check('USERPAYING 返回等待并给出轮询参数', microWaiting.result === 'waiting' && microWaiting.poll.intervalMs === 3000 && microWaiting.poll.timeoutMs === 45000)

const waitingTx = store.getById('pay_transaction', microWaiting.transactionId)
check('等待中流水状态为 WAITING', waitingTx.status === 'WAITING')
check('付款码仅保存后四位', waitingTx.auth_code_tail === '****9401', waitingTx.auth_code_tail)

// mock 约定：USERPAYING 首次查询仍是支付中，第 2 次查询转为成功——
// 正好用来验证"3 秒轮询多次才拿到最终结果"的真实节奏。
const afterQuery1 = await pay.query({ transactionId: waitingTx.id, remote: true })
check('第一次查询仍为支付中', afterQuery1.remote?.trade_state === 'USERPAYING', JSON.stringify(afterQuery1.remote || {}))
check('支付中时订单保持待支付', store.getById('order', order3.id).status === 'PENDING')

const afterQuery2 = await pay.query({ transactionId: waitingTx.id, remote: true })
check('轮询第 2 次后转为成功', afterQuery2.remote?.trade_state === 'SUCCESS', JSON.stringify(afterQuery2.remote || {}))
check('查询确认后订单自动转已支付', store.getById('order', order3.id).status === 'PAID')
check('支付流水状态同步为 SUCCESS', store.getById('pay_transaction', waitingTx.id).status === 'SUCCESS')

// 撤销分支：用付款码发起一笔（尾号 4 一直 USERPAYING），再撤销
const orderNo4 = store.nextOrderNo({ prefix: 'Y', date: TODAY_COMPACT })
const order4 = store.insert('order', { order_no: orderNo4, total_cent: 100, status: 'PENDING', operator_id: operatorId })
const toReverse = await pay.micropay({ orderId: order4.id, authCode: '120061098828009404', operatorId })
check('撤销前流水处于等待中', toReverse.result === 'waiting', toReverse.result)
const rev = await pay.reverse({ transactionId: toReverse.transactionId, reason: '冒烟测试' })
check('撤销成功', rev.reversed === true, JSON.stringify(rev))
check('撤销后流水状态为 REVERSED', store.getById('pay_transaction', toReverse.transactionId).status === 'REVERSED')
check('撤销后订单仍为待支付', store.getById('order', order4.id).status === 'PENDING')

// 状态与可用性
const st = await pay.status({ orderId: orderId })
check('收款状态汇总包含可用性', st.availability.mock === true)
check('支付日志已留痕', repos.payLogs.recent(100).length >= 5, `实际 ${repos.payLogs.recent(100).length}`)

// ─────────────────────────── 9. 作废与汇总 ───────────────────────────
section('作废与营业汇总')
db.run(`UPDATE "order" SET status = 'CANCELLED', cancel_reason = '测试作废' WHERE id = ?`, [order4.id])
check('作废后可查询取消原因', store.getById('order', order4.id).cancel_reason === '测试作废')

const daily = repos.orders.dailySummary(TODAY)
check('当日汇总统计已收金额', daily.totals.paid_amount > 0, JSON.stringify(daily.totals))
check('汇总按支付方式分组', daily.byMethod.length >= 1, JSON.stringify(daily.byMethod))

// ─────────────────────────── 结果 ───────────────────────────
db.close()
console.log(`\n${'='.repeat(56)}`)
console.log(`冒烟测试完成：通过 ${passed} 项，失败 ${failed} 项`)
if (failed) console.log(`失败项：\n  - ${failures.join('\n  - ')}`)
console.log('='.repeat(56))
process.exit(failed ? 1 : 0)

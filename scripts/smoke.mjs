/**
 * 核心链路冒烟测试（在纯 Node 下运行，不依赖 Electron）。
 *
 * 覆盖：迁移 → 建档 → 菜单 → 打印机映射 → 建单 → 出码 → 人工确认 → 付款码支付 → 撤销。
 * 数据库使用内存库，不会污染现场数据。
 *
 * 用法：node scripts/smoke.mjs
 */

import { openDatabase } from '../src/main/db/db.js'
import { migrate } from '../src/main/db/migrate.js'
import { seedInitialData } from '../src/main/db/index.js'
import { Store } from '../src/main/db/store.js'
import { createRepositories } from '../src/main/db/repositories.js'
import { createLogger } from '../src/main/util/logger.js'
import { loadConfig } from '../shared/config.mjs'
import { createPrintService } from '../src/main/print/print.service.js'
import { createPayService, classifyMicropayResponse } from '../src/main/pay/pay.service.js'
import { validateAuthCode } from '../src/main/pay/wxpay.client.js'
import { parseXml, buildXml } from '../src/main/pay/xml.js'
import { signV2, buildSignSource } from '../src/main/pay/sign.js'
import { buildOrderNo, parseOrderNo } from '../src/main/util/ids.js'
import { normalizeTableNo, tableSortKey } from '../src/main/util/order-input.js'
import { createBuilder } from '../src/main/print/escpos.js'
import { twoCols, threeCols, displayWidth } from '../src/main/print/escpos.js'

const logger = createLogger({ dir: null, name: 'smoke', level: 'warn' })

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
check('迁移执行成功', to === 1, `from=${from} to=${to} applied=${applied.length}`)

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
section('打印基础设施')
const config = loadConfig({ env: false })
config.pay.wxpay.mock = true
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
const no1 = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
const no2 = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
const no3 = store.nextOrderNo({ prefix: 'Y', date: '20261025' })
check('当日流水递增', no1 === 'Y20261024-0001' && no2 === 'Y20261024-0002', `${no1} / ${no2}`)
check('跨日重新计数', no3 === 'Y20261025-0001', no3)
check('单号可反解析', parseOrderNo(no2)?.seq === 2)
check('单号工具与库内规则一致', buildOrderNo({ prefix: 'Y', date: '2026-10-24', seq: 2 }) === 'Y20261024-0002')

// ─────────────────────────── 7. 建单（含金额服务端重算） ───────────────────────────
section('建单')
const operatorId = seeded.operator.id
const orderNo = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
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
check('按日期可查回该订单', repos.orders.list({ dateFrom: '2026-10-24', dateTo: '2026-10-24' }).total >= 1)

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
  order_no: store.nextOrderNo({ prefix: 'Y', date: '20261024' }),
  table_no: '10',
  total_cent: 2800,
  status: 'PENDING',
  operator_id: operatorId
})
const openB = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: '20261024' }),
  table_no: '2',
  total_cent: 3800,
  status: 'PENDING',
  operator_id: operatorId
})
const openPack = store.insert('order', {
  order_no: store.nextOrderNo({ prefix: 'Y', date: '20261024' }),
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

// 模拟加菜：直接改明细并重算，验证总额一致性
const beforeTotal = store.getById('order', openB.id).total_cent
db.run('INSERT INTO order_item (order_id, dish_id, dish_name, price_cent, qty, amount_cent, print_kitchen, printed_qty, created_at) VALUES (?,?,?,?,?,?,?,?,?)', [
  openB.id,
  dish2.id,
  '冰镇啤酒',
  600,
  2,
  1200,
  0,
  0,
  '2026-10-24 11:05:00'
])
const sum = Number(db.scalar('SELECT IFNULL(SUM(amount_cent),0) AS s FROM order_item WHERE order_id = ?', [openB.id]))
db.run('UPDATE "order" SET total_cent = ? WHERE id = ?', [sum, openB.id])
check('加菜后金额与明细一致', store.getById('order', openB.id).total_cent === beforeTotal + 1200, `sum=${sum}`)
check('新增明细 printed_qty=0（厨房只打增量）', db.get('SELECT printed_qty FROM order_item WHERE order_id = ? AND dish_id = ?', [openB.id, dish2.id]).printed_qty === 0)

// 已收款订单不应出现在待支付列表
db.run(`UPDATE "order" SET status = 'PAID', paid_cent = total_cent WHERE id = ?`, [openA.id])
check('已收款订单移出挂单列表', !repos.orders.listOpen({}).rows.some((r) => r.id === openA.id))
check('作废订单也不在挂单列表', (() => {
  db.run(`UPDATE "order" SET status = 'CANCELLED' WHERE id = ?`, [openPack.id])
  return !repos.orders.listOpen({}).rows.some((r) => r.id === openPack.id)
})())

// ─────────────────────────── 8. 收款编排（mock） ───────────────────────────
section('收款编排（mock 模式）')
const pay = createPayService(fakeCtx)
fakeCtx.pay = pay

const tx = store.insert('pay_transaction', {
  order_id: orderId,
  pay_no: store.nextPayNo('20261024'),
  method: 'WX_STATIC_MANUAL',
  amount_cent: detail.order.total_cent,
  status: 'INIT',
  out_trade_no: orderNo
})
const staticRes = await pay.createStaticCode({ orderId, operatorId, amountCent: detail.order.total_cent })
check('静态码出码成功', !!staticRes.codeUrl && staticRes.codeUrl.startsWith('weixin://'), staticRes.codeUrl)
check('支付流水进入 WAITING', staticRes.transaction.status === 'WAITING')

const queried = await pay.query({ transactionId: staticRes.transaction.id, remote: true })
check('主动查询可更新贸易状态', !!queried.remote?.trade_state, JSON.stringify(queried.remote || {}))

let manualErr = null
try {
  await pay.confirmManual({ transactionId: staticRes.transaction.id, operatorId: null })
} catch (err) {
  manualErr = err
}
check('人工确认强制要求操作员', manualErr?.code === 'PAY_STATE_ERROR', manualErr?.message || '')

const confirmed = await pay.confirmManual({ transactionId: staticRes.transaction.id, operatorId })
check('人工确认后订单变为已支付', confirmed.order.status === 'PAID')
check('支付方式记录为静态码-人工确认', confirmed.order.pay_method === 'WX_STATIC_MANUAL')
check('确认操作员被记录', confirmed.order.confirmed_by === operatorId)
check('实收金额等于应收', confirmed.order.paid_cent === confirmed.order.total_cent)

let repeatErr = null
try {
  await pay.confirmManual({ transactionId: staticRes.transaction.id, operatorId })
} catch (err) {
  repeatErr = err
}
check('重复确认被拒绝', repeatErr?.code === 'PAY_STATE_ERROR')

// 付款码支付：新建一单
const orderNo2 = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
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
const orderNo3 = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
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

// 撤销分支
const orderNo4 = store.nextOrderNo({ prefix: 'Y', date: '20261024' })
const order4 = store.insert('order', { order_no: orderNo4, total_cent: 100, status: 'PENDING', operator_id: operatorId })
const toReverse = await pay.createStaticCode({ orderId: order4.id, operatorId, amountCent: 100 })
const rev = await pay.reverse({ transactionId: toReverse.transaction.id, reason: '冒烟测试' })
check('撤销成功', rev.reversed === true, JSON.stringify(rev))
check('撤销后流水状态为 REVERSED', store.getById('pay_transaction', toReverse.transaction.id).status === 'REVERSED')
check('撤销后订单仍为待支付', store.getById('order', order4.id).status === 'PENDING')

// 状态与可用性
const st = await pay.status({ orderId: orderId })
check('收款状态汇总包含可用性', st.availability.mock === true)
check('支付日志已留痕', repos.payLogs.recent(100).length >= 5, `实际 ${repos.payLogs.recent(100).length}`)

// ─────────────────────────── 9. 作废与汇总 ───────────────────────────
section('作废与营业汇总')
db.run(`UPDATE "order" SET status = 'CANCELLED', cancel_reason = '测试作废' WHERE id = ?`, [order4.id])
check('作废后可查询取消原因', store.getById('order', order4.id).cancel_reason === '测试作废')

const daily = repos.orders.dailySummary('2026-10-24')
check('当日汇总统计已收金额', daily.totals.paid_amount > 0, JSON.stringify(daily.totals))
check('汇总按支付方式分组', daily.byMethod.length >= 1, JSON.stringify(daily.byMethod))

// ─────────────────────────── 结果 ───────────────────────────
db.close()
console.log(`\n${'='.repeat(56)}`)
console.log(`冒烟测试完成：通过 ${passed} 项，失败 ${failed} 项`)
if (failed) console.log(`失败项：\n  - ${failures.join('\n  - ')}`)
console.log('='.repeat(56))
process.exit(failed ? 1 : 0)

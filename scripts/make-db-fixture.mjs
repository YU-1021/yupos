/**
 * 生成 C# 侧的数据层夹具（P1 的输入）。
 *
 * 用途：C# 重构要"逐字段复刻"旧库结构，而**权威依据是旧版迁移跑出来的真实 DDL**，
 * 不是照着 schema.js 猜（schema.js 是最初建表用的，真正的形态由 6 个迁移叠加而成）。
 *
 * 产出：
 *   dotnet/tests/fixtures/reference-v6.db   —— 结构与最新迁移完全一致的空库（带少量代表性数据）
 *   dotnet/tests/fixtures/reference-v6.schema.sql —— 从 sqlite_master 导出的 DDL，供人工对照
 *
 * 用法：node scripts/make-db-fixture.mjs
 * 注意：产物在 .gitignore 里（含经营数据形态），只在本机使用。
 */

import { register } from 'node:module'
import path from 'node:path'
import fs from 'node:fs'
import { pathToFileURL } from 'node:url'

const here = path.resolve('scripts')
register('./alias-loader.mjs', pathToFileURL(here + path.sep).href)

const OUT_DIR = path.resolve('dotnet/tests/fixtures')
const DB_FILE = path.join(OUT_DIR, 'reference-v6.db')
const SQL_FILE = path.join(OUT_DIR, 'reference-v6.schema.sql')
const SNAPSHOT_FILE = path.join(OUT_DIR, 'expected-schema-v6.txt')

const { openDatabase } = await import('../src/main/db/db.js')
const { migrate } = await import('../src/main/db/migrate.js')
const { Store } = await import('../src/main/db/store.js')
const { createLogger } = await import('../src/main/util/logger.js')

fs.mkdirSync(OUT_DIR, { recursive: true })
for (const f of [DB_FILE, `${DB_FILE}-wal`, `${DB_FILE}-shm`]) {
  if (fs.existsSync(f)) fs.unlinkSync(f)
}

const logger = createLogger({ dir: null, name: 'fixture', level: 'warn' })
const db = await openDatabase({ file: DB_FILE, logger })
const result = migrate(db, logger)
const store = new Store({ db, logger })

// ── 代表性数据：覆盖各张表以及"加菜/退菜/临时菜品/非厨房菜"这些边界 ──
const hotCat = store.insert('category', { name: '热菜', sort_no: 1, is_enabled: 1 })
const coldCat = store.insert('category', { name: '凉菜', sort_no: 2, is_enabled: 1 })
const drinkCat = store.insert('category', { name: '酒水', sort_no: 3, is_enabled: 1 })

const receiptPrinter = store.insert('printer', {
  name: '前台小票机',
  usage: 'receipt',
  paper_cols: 32,
  cut_mode: 0,
  is_default: 1,
  is_enabled: 1
})
const kitchenPrinter = store.insert('printer', {
  name: '厨房打印机',
  usage: 'kitchen',
  paper_cols: 32,
  cut_mode: 0,
  is_default: 0,
  is_enabled: 1
})

const dishHot = store.insert('dish', {
  category_id: hotCat.id,
  name: '小炒肉',
  price_cent: 2800,
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  is_enabled: 1
})
const dishCold = store.insert('dish', {
  category_id: coldCat.id,
  name: '拍黄瓜',
  price_cent: 1200,
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  is_enabled: 1
})
// 不参与厨房打印的菜（酒水）：出菜单要列、厨房单不能列
const dishDrink = store.insert('dish', {
  category_id: drinkCat.id,
  name: '冰镇啤酒',
  price_cent: 600,
  print_kitchen: 0,
  is_enabled: 1
})

const cashier = store.insert('operator', {
  name: '收银员',
  role: 'cashier',
  is_enabled: 1
})
const boss = store.insert('operator', {
  name: '老板',
  role: 'manager',
  is_enabled: 1
})

store.upsertSetting?.('app.shopName', '夹具大排档')

// 订单 1：待支付，含原始行 + 加菜行 + 退菜行 + 临时菜品
const orderNo1 = store.nextOrderNo({ prefix: 'Y', date: '20261031' })
const o1 = store.insert('order', {
  order_no: orderNo1,
  table_no: '6',
  people_count: 3,
  total_cent: 6400,
  status: 'PENDING',
  operator_id: cashier.id,
  remark: '先上凉菜',
  created_at: '2026-10-31 12:00:00'
})
store.insert('order_item', {
  order_id: o1.id,
  dish_id: dishHot.id,
  dish_name: '小炒肉',
  category_id: hotCat.id,
  category_name: '热菜',
  price_cent: 2800,
  qty: 2,
  amount_cent: 5600,
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  printed_qty: 2,
  change_type: 'NORMAL'
})
store.insert('order_item', {
  order_id: o1.id,
  dish_id: dishDrink.id,
  dish_name: '冰镇啤酒',
  category_id: drinkCat.id,
  category_name: '酒水',
  price_cent: 600,
  qty: 2,
  amount_cent: 1200,
  print_kitchen: 0,
  printed_qty: 0,
  change_type: 'NORMAL'
})
store.insert('order_item', {
  order_id: o1.id,
  dish_id: dishCold.id,
  dish_name: '拍黄瓜',
  category_id: coldCat.id,
  category_name: '凉菜',
  price_cent: 1200,
  qty: 1,
  amount_cent: 1200,
  print_kitchen: 1,
  kitchen_printer_id: kitchenPrinter.id,
  change_type: 'ADD',
  change_qty: 1,
  changed_by: cashier.id,
  changed_at: '2026-10-31 12:05:00'
})
// 退掉加菜：验证"加菜也能退"
const coldRow = db.get(
  'SELECT id FROM order_item WHERE order_id = ? AND change_type = ? LIMIT 1',
  [o1.id, 'ADD']
)
store.insert('order_item', {
  order_id: o1.id,
  dish_id: dishCold.id,
  dish_name: '拍黄瓜',
  category_id: coldCat.id,
  category_name: '凉菜',
  price_cent: 1200,
  qty: 1,
  amount_cent: 1200,
  print_kitchen: 1,
  change_type: 'VOID',
  change_qty: 1,
  ref_item_id: coldRow.id,
  changed_by: cashier.id,
  changed_at: '2026-10-31 12:10:00'
})
// 临时菜品：置顶（负 seq）、不进厨房单
store.insert('order_item', {
  order_id: o1.id,
  dish_name: '老板特调',
  price_cent: 8888,
  qty: 1,
  amount_cent: 8888,
  print_kitchen: 0,
  is_custom: 1,
  seq: -1,
  change_type: 'NORMAL'
})

// 订单 2：已收款（现金），用来验证按日期查询与营业汇总
const orderNo2 = store.nextOrderNo({ prefix: 'Y', date: '20261031' })
const o2 = store.insert('order', {
  order_no: orderNo2,
  table_no: '2',
  total_cent: 2800,
  paid_cent: 2800,
  status: 'PAID',
  pay_method: 'CASH',
  operator_id: cashier.id,
  confirmed_by: cashier.id,
  paid_at: '2026-10-31 12:30:00',
  created_at: '2026-10-31 12:20:00'
})
store.insert('order_item', {
  order_id: o2.id,
  dish_id: dishHot.id,
  dish_name: '小炒肉',
  category_id: hotCat.id,
  category_name: '热菜',
  price_cent: 2800,
  qty: 1,
  amount_cent: 2800,
  print_kitchen: 1,
  printed_qty: 1,
  change_type: 'NORMAL'
})
store.insert('pay_transaction', {
  order_id: o2.id,
  pay_no: store.nextPayNo('20261031'),
  method: 'CASH',
  amount_cent: 2800,
  status: 'SUCCESS',
  out_trade_no: `CASH${o2.id}`,
  operator_id: cashier.id
})

// 订单 3：已作废，验证汇总里的"已作废"计数
const orderNo3 = store.nextOrderNo({ prefix: 'Y', date: '20261031' })
store.insert('order', {
  order_no: orderNo3,
  table_no: '9',
  total_cent: 1200,
  status: 'CANCELLED',
  cancel_reason: '客人走了',
  operator_id: cashier.id,
  created_at: '2026-10-31 13:00:00'
})

// 一条支付请求日志（pay_log 是增长最快的表，要确保字段对齐）
store.insert('pay_log', {
  transaction_id: null,
  out_trade_no: 'PROBE0001',
  api: 'micropay',
  request_xml: '<xml><out_trade_no>PROBE0001</out_trade_no></xml>',
  response_xml: '<xml><return_code>SUCCESS</return_code></xml>',
  http_status: 200,
  cost_ms: 118,
  ok: 1
})

// ── 导出 DDL 供人工对照 ──
const objects = db.all(
  `SELECT type, name, tbl_name, sql FROM sqlite_master
    WHERE name NOT LIKE 'sqlite_%' AND sql IS NOT NULL
    ORDER BY CASE type WHEN 'table' THEN 1 WHEN 'index' THEN 2 ELSE 3 END, name`
)
const ddl = [
  `-- 由 scripts/make-db-fixture.mjs 从真实迁移结果导出，请勿手改`,
  `-- 迁移版本：PRAGMA user_version = ${result?.to ?? '?'}`,
  `-- 生成时间：${new Date().toISOString()}`,
  '',
  ...objects.map((o) => `${o.sql};`)
].join('\n')
fs.writeFileSync(SQL_FILE, `${ddl}\n`, 'utf8')

// ── 导出"确定性结构快照" ──
//
// 为什么不用二进制库当基准：现场库含真实经营数据，不能入库；
// 而"结构是否漂移"这件事完全可以用纯文本表达。于是把结构规范化成文本快照并入库，
// C# 侧按同样的规则生成本地快照来比对 —— 这样 CI 上也能验证，且不含任何经营数据。
//
// 规范化规则（C# 侧必须完全一致，见 SchemaSnapshot.cs）：
//   · 表按名字排序；列按 cid；外键按 id,seq；索引按名字，索引列按 seqno
//   · 默认值为 NULL 时写 NULL，否则原样写（SQLite 返回的字符串）
//   · 每行一条记录，格式固定，避免空格/顺序差异造成假失败
function snapshot(db) {
  const lines = []
  const version = Number(db.scalar('PRAGMA user_version') || 0)
  const tables = db
    .all(
      `SELECT name FROM sqlite_master
        WHERE type='table' AND name NOT LIKE 'sqlite_%'
        ORDER BY name`
    )
    .map((r) => r.name)

  lines.push(`schema-version=${version}`)
  lines.push(`tables=${tables.length}`)

  for (const table of tables) {
    lines.push(`table|${table}`)

    for (const c of db.all(`PRAGMA table_info("${table}")`)) {
      const dflt = c.dflt_value === null || c.dflt_value === undefined ? 'NULL' : c.dflt_value
      lines.push(
        `  column|cid=${c.cid}|name=${c.name}|type=${c.type}|notnull=${c.notnull}|default=${dflt}|pk=${c.pk}`
      )
    }

    for (const fk of db.all(`PRAGMA foreign_key_list("${table}")`)) {
      lines.push(
        `  fk|id=${fk.id}|seq=${fk.seq}|table=${fk.table}|from=${fk.from}|to=${fk.to}` +
          `|on_update=${fk.on_update}|on_delete=${fk.on_delete}|match=${fk.match}`
      )
    }

    const indexes = db.all(`PRAGMA index_list("${table}")`).sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0))
    for (const idx of indexes) {
      const cols = db
        .all(`PRAGMA index_info("${idx.name}")`)
        .map((ci) => `${ci.seqno}:${ci.name ?? '(expr)'}`)
        .join(',')
      lines.push(
        `  index|name=${idx.name}|unique=${idx.unique}|origin=${idx.origin}|partial=${idx.partial}|columns=${cols}`
      )
    }
  }

  return `${lines.join('\n')}\n`
}

const snapshotText = snapshot(db)
fs.writeFileSync(SNAPSHOT_FILE, snapshotText, 'utf8')

const counts = {}
for (const row of db.all(
  `SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name`
)) {
  counts[row.name] = db.scalar(`SELECT COUNT(*) FROM "${row.name}"`)
}
// 旧版用 PRAGMA user_version 记录版本号，没有独立的版本表
const migVersion = Number(db.scalar('PRAGMA user_version') || 0)

db.close()

console.log('夹具已生成')
console.log('  数据库 :', DB_FILE)
console.log('  DDL    :', SQL_FILE)
console.log('  迁移版本:', migVersion)
console.log('  表数量 :', Object.keys(counts).length)
console.log('  行数   :', JSON.stringify(counts))

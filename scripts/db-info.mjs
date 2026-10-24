/**
 * 只读查看真实数据库的内容概览。
 * 用法：node scripts/db-info.mjs [db路径]
 */

import { DatabaseSync } from 'node:sqlite'
import os from 'node:os'
import path from 'node:path'
import fs from 'node:fs'

const file = process.argv[2] || path.join(os.homedir(), 'AppData', 'Roaming', 'yupos', 'data', 'yupos.db')

if (!fs.existsSync(file)) {
  console.error('数据库不存在:', file)
  process.exit(1)
}

const db = new DatabaseSync(file, { readOnly: true })

const size = (p) => (fs.existsSync(p) ? `${(fs.statSync(p).size / 1024).toFixed(1)} KB` : '-')
console.log('数据库文件 :', file)
console.log('主库大小   :', size(file))
console.log('WAL 大小   :', size(`${file}-wal`), '（WAL 模式下这部分也是数据，备份要一起带）')
console.log('SSHM 大小  :', size(`${file}-shm`))
console.log('user_version:', db.prepare('PRAGMA user_version').get().user_version)
console.log('journal_mode:', db.prepare('PRAGMA journal_mode').get().journal_mode)
console.log('sqlite 版本:', db.prepare('SELECT sqlite_version() AS v').get().v)

const tables = db
  .prepare("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name")
  .all()
  .map((r) => r.name)

console.log(`\n表（${tables.length} 张）：`)
for (const name of tables) {
  const count = db.prepare(`SELECT COUNT(*) AS c FROM "${name}"`).get().c
  console.log(`  ${name.padEnd(18)} ${String(count).padStart(6)} 行`)
}

const orders = db
  .prepare('SELECT order_no, table_no, total_cent, status, pay_method, created_at FROM "order" ORDER BY id DESC LIMIT 10')
  .all()
if (orders.length) {
  console.log('\n最近订单：')
  for (const o of orders) {
    console.log(
      `  ${o.order_no}  桌${o.table_no || '-'}  ¥${(o.total_cent / 100).toFixed(2)}  ${o.status}  ${o.pay_method || '-'}  ${o.created_at}`
    )
  }
}

db.close()

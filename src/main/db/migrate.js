/**
 * 迁移执行器。
 * 采用 PRAGMA user_version 记录版本号，逐版本顺序执行，失败即中断。
 */

import {
  MIGRATION_001_INIT,
  MIGRATION_002_ITEM_CHANGE,
  MIGRATION_003_PRINT_TICKET,
  MIGRATION_004_FIX_NON_PRINT_FLAG,
  MIGRATION_005_SLIP_PRINTED,
  MIGRATION_006_ORDER_INDEX
} from './migrations.js'

export const MIGRATIONS = [
  { version: 1, name: 'init', sql: MIGRATION_001_INIT },
  { version: 2, name: 'item-change-tracking', sql: MIGRATION_002_ITEM_CHANGE },
  { version: 3, name: 'print-ticket', sql: MIGRATION_003_PRINT_TICKET },
  { version: 4, name: 'fix-non-print-flag', sql: MIGRATION_004_FIX_NON_PRINT_FLAG },
  { version: 5, name: 'slip-printed', sql: MIGRATION_005_SLIP_PRINTED },
  { version: 6, name: 'order-query-index', sql: MIGRATION_006_ORDER_INDEX }
]

export function currentVersion(db) {
  return Number(db.scalar('PRAGMA user_version') || 0)
}

/**
 * 执行未应用的迁移。
 * @param {import('./db.js').Db} db
 * @param {object} logger
 * @returns {{ from:number, to:number, applied:string[] }}
 */
export function migrate(db, logger) {
  const pending = MIGRATIONS.filter((m) => m.version > 0).sort((a, b) => a.version - b.version)
  const from = currentVersion(db)
  const applied = []

  for (const migration of pending) {
    if (migration.version <= from) continue
    logger?.info(`应用数据库迁移 #${migration.version} (${migration.name})`)
    db.tx(() => {
      db.exec(migration.sql)
      db.exec(`PRAGMA user_version = ${migration.version}`)
    })
    applied.push(`${migration.version}:${migration.name}`)
  }

  const to = currentVersion(db)
  if (applied.length) logger?.info(`数据库迁移完成: v${from} → v${to}`)
  else logger?.info(`数据库结构已是最新: v${to}`)
  return { from, to, applied }
}

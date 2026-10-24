/**
 * 数据库装配入口：打开连接 → 执行迁移 → 首次初始化种子数据 → 暴露仓储。
 */

import path from 'node:path'
import { openDatabase } from './db.js'
import { migrate } from './migrate.js'
import { Store } from './store.js'
import { createRepositories } from './repositories.js'
import { formatDateTime } from '../util/time.js'
import { hashPassword } from '../util/password.js'

const SEED_CATEGORIES = ['热菜', '凉菜', '主食', '酒水饮料']
const DEFAULT_OPERATOR = { name: '收银员', password: '1234', role: 'manager' }

/**
 * @param {{ file:string, logger:object, seed?:boolean }} opts
 */
export async function initDatabase({ file, logger, seed = true }) {
  const db = await openDatabase({ file, logger })
  const opened = migrate(db, logger)
  const store = new Store({ db, logger })
  const repos = createRepositories({ store, db, logger })

  const seeded = seed ? seedInitialData({ store, db, logger }) : null

  return { db, store, repos, migrations: opened, seeded, path: file }
}

/** 首次运行写入最小可用数据；已有数据时不做任何改动 */
export function seedInitialData({ store, db, logger }) {
  const result = { categories: 0, operator: null }

  const categoryCount = Number(db.scalar('SELECT COUNT(*) FROM category') || 0)
  if (categoryCount === 0) {
    db.tx(() => {
      SEED_CATEGORIES.forEach((name, index) => {
        store.insert('category', { name, sort_no: (index + 1) * 10, is_enabled: 1 })
      })
    })
    result.categories = SEED_CATEGORIES.length
    logger?.info(`已初始化 ${SEED_CATEGORIES.length} 个默认分类`)
  }

  const operatorCount = Number(db.scalar('SELECT COUNT(*) FROM operator') || 0)
  if (operatorCount === 0) {
    const { id } = store.insert('operator', {
      name: DEFAULT_OPERATOR.name,
      pwd_hash: hashPassword(DEFAULT_OPERATOR.password),
      role: DEFAULT_OPERATOR.role,
      is_enabled: 1
    })
    // 默认打印机占位：名称留空表示尚未绑定，避免误打印到错误设备
    result.operator = { id, name: DEFAULT_OPERATOR.name, defaultPassword: DEFAULT_OPERATOR.password }
    logger?.warn(
      `已创建默认操作员「${DEFAULT_OPERATOR.name}」，初始口令 ${DEFAULT_OPERATOR.password}，请登录后立即修改`
    )
  }

  // 记录首次初始化时间
  if (!store.getSetting('app.initialized_at')) {
    store.setSetting('app.initialized_at', formatDateTime())
  }

  return result
}

export function databaseFile(userDataDir) {
  return path.join(userDataDir, 'data', 'yupos.db')
}

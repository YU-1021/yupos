/**
 * 应用上下文（IoC 容器）。
 *
 * 主进程各模块通过 ctx 取用依赖（db / store / repos / services / config / logger），
 * 避免全局单例散落，也便于后续替换实现（例如把 node:sqlite 换成 better-sqlite3）。
 */

import path from 'node:path'
import { app } from 'electron'
import { EVENTS } from '@shared/ipc-contract.mjs'
import { createLogger } from './util/logger.js'
import { loadConfig, writeConfigTemplate, mergeConfig, applyMode, inferMode, APP_MODE_TEXT } from '@shared/config.mjs'
import { initDatabase, databaseFile } from './db/index.js'
import { createPrintService } from './print/print.service.js'
import { localIPv4, hostname, platformInfo } from './util/netinfo.js'
import { createPayService } from './pay/pay.service.js'

export async function createAppContext({ dev = false, configDir, env = process.env } = {}) {
  const userDataDir = app.getPath('userData')
  const logsDir = path.join(userDataDir, 'logs')
  const logger = createLogger({ dir: logsDir, name: 'main', level: dev ? 'debug' : 'info' })
  logger.rotate()

  const config = loadConfig({ configDir, userConfigDir: userDataDir, logger })
  // 现场可改的用户级配置模板（已存在则不覆盖）
  writeConfigTemplate(path.join(userDataDir, 'app.config.json'), config)

  if (!configDir) {
    logger.warn('未找到随包 config 目录，本次使用内置默认配置（打包时请确认 extraResources 已包含 config）')
  }

  const dbFile = databaseFile(userDataDir)
  const { db, store, repos, migrations, seeded } = await initDatabase({ file: dbFile, logger })

  // 现场改动（setting 表）必须先合并进配置，
  // 否则打印/支付服务会拿到默认门店名等旧值。
  try {
    const { loadOverrides } = await import('./ipc/setting.ipc.js')
    const overrides = loadOverrides(store)
    const explicitMode = overrides?.app?.mode
    Object.assign(config, mergeConfig(config, overrides))
    // 旧配置兼容：没设过 mode 但历史上开过模拟开关 → 按模拟模式接管
    config.app.mode = inferMode(config, explicitMode)
  } catch (err) {
    logger.warn('加载配置覆盖失败，使用默认配置:', err?.message)
  }

  // 由运行模式统一派生"是否用真实打印机/真实支付"，避免两处开关互相打架
  const modeState = applyMode(config)
  logger.info(`运行模式：${APP_MODE_TEXT[modeState.mode]}（打印模拟=${modeState.simulate ? '开' : '关'} 支付模拟=${modeState.mock ? '开' : '关'}）`)

  const ctx = {
    dev,
    /** 版本号由构建期从 package.json 注入，见 electron.vite.config.mjs */
    appVersion: typeof __APP_VERSION__ !== 'undefined' ? __APP_VERSION__ : '0.0.0',
    env,
    logger,
    config,
    paths: { userDataDir, logsDir, configDir, dbFile },
    db,
    store,
    repos,
    migrations,
    seeded,
    ipc: null,
    mainWindow: null,
    /** 当前登录操作员（内存态，重启需重新登录） */
    session: { operator: null },
    net: { localIPv4: localIPv4(), hostname: hostname() },
    platform: platformInfo()
  }

  // emit 必须在创建各服务之前定义：
  // print/pay 服务内部会通过 ctx.emit 推送事件（打印结果、支付进度），
  // 若此时 ctx.emit 尚不存在，闭包里取到的就是 undefined，事件会被静默吞掉。
  /** 向渲染进程推送事件（窗口未就绪时静默丢弃） */
  ctx.emit = (channel, payload) => {
    try {
      const win = ctx.mainWindow
      if (win && !win.isDestroyed()) win.webContents.send(channel, payload)
    } catch (err) {
      logger.warn(`事件推送失败 ${channel}:`, err?.message)
    }
  }

  ctx.print = createPrintService(ctx)
  ctx.pay = createPayService(ctx)

  ctx.notice = (level, message, extra = {}) =>
    ctx.emit(EVENTS.APP_NOTICE, { level, message, ...extra })

  ctx.setMainWindow = (win) => {
    ctx.mainWindow = win
  }

  ctx.dispose = () => {
    try {
      db.close()
    } catch {
      /* ignore */
    }
    logger.info('数据库已关闭，应用上下文释放完成')
    logger.close()
  }

  logger.info(
    `上下文初始化完成 | 门店=${config.app.shopName} | 机器号=${config.app.machineNo} | ` +
      `数据库=${dbFile} | 迁移=${migrations.from}→${migrations.to} | ` +
      `支付模拟=${config.pay.wxpay.mock ? '开' : '关'}`
  )
  if (seeded?.operator) {
    ctx.notice('warn', `首次运行已创建默认操作员「${seeded.operator.name}」，初始口令 1234，请及时修改`)
  }

  return ctx
}

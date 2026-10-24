/**
 * 系统级通道：应用信息、健康自检、操作员会话。
 */

import { IPC } from './channels.js'
import { badRequest, notFound } from '../util/errors.js'
import { hashPassword, verifyPassword, hasPassword } from '../util/password.js'
import { formatDateTime } from '../util/time.js'
import { localIPv4 } from '../util/netinfo.js'
import { encodingAvailable } from '../print/encoding.js'
import { preflight } from '../boot-guard.js'
import { exportDiagnostics, backupDatabase } from '../maintenance.js'
import { resolveOutputDir } from '../output-paths.js'
import { applyMode, APP_MODE_TEXT } from '@shared/config.mjs'

export function registerAppHandlers(handle, ctx) {
  const { repos, store, db, config, session } = ctx

  handle(IPC.APP_INFO, () => appInfoSnapshot())

  /**
   * 健康/自检数据。抽成函数，避免"界面看到的"和"诊断导出的"两处各写一遍而走样。
   */
  function healthSnapshot() {
    const dbHealth = db.health()
    const guard = preflight({ userDataDir: ctx.paths.userDataDir })
    const pay = ctx.pay.availability()
    const simulate = ctx.print.simulateStatus()
    return {
      ok: dbHealth.ok,
      database: dbHealth,
      migrations: { current: ctx.migrations.to, applied: ctx.migrations.applied },
      data: store.summary(),
      /** 生产运维真正要看的几件事：磁盘、打印机、真实支付 */
      runtime: {
        diskFreeMB: guard.freeMB,
        dataDir: ctx.paths.userDataDir,
        printSimulate: !!simulate.simulate,
        printTargetDir: simulate.dir,
        payMock: !!pay.mock,
        payReady: !!pay.ready,
        printersConfigured: Number(db.scalar('SELECT COUNT(*) FROM printer') || 0),
        lastPrintAt: db.scalar('SELECT MAX(created_at) FROM print_log'),
        lastPayAt: db.scalar('SELECT MAX(created_at) FROM pay_transaction')
      },
      problems: [
        ...(dbHealth.ok ? [] : [`数据库异常: ${dbHealth.message}`]),
        ...guard.problems,
        ...pay.problems,
        ...(encodingAvailable() ? [] : ['缺少 GB18030 编码器，中文小票可能乱码']),
        ...(simulate.simulate ? ['当前为打印模拟模式：小票不会送到真实打印机'] : []),
        ...(pay.mock ? ['当前为支付模拟模式：不会产生真实扣款'] : [])
      ],
      checkedAt: formatDateTime()
    }
  }

  function appInfoSnapshot() {
    const modeState = applyMode(config)
    return {
      name: 'yupos',
      version: ctx.appVersion || '0.0.0',
      shopName: config.app.shopName,
      machineNo: config.app.machineNo,
      dev: !!ctx.dev,
      /** 运行模式（生产/模拟）：界面顶部状态栏与设置页显示用 */
      mode: {
        mode: modeState.mode,
        modeText: APP_MODE_TEXT[modeState.mode],
        mock: modeState.mock,
        simulate: modeState.simulate,
        wxEnabled: modeState.wxEnabled
      },
      platform: ctx.platform,
      net: { localIPv4: localIPv4(), hostname: ctx.net.hostname },
      paths: { userDataDir: ctx.paths.userDataDir, dbFile: ctx.paths.dbFile, logsDir: ctx.paths.logsDir },
      pay: ctx.pay.availability(),
      payMethods: ctx.pay.methodOptions(),
      printerEncoding: { encoding: 'GB18030', available: encodingAvailable() }
    }
  }

  handle(IPC.APP_HEALTH, () => healthSnapshot())

  handle(IPC.SESSION_GET, () => ({ operator: session.operator }))

  /**
   * 一键导出诊断信息：运行环境 + 数据文件 + 业务量 + 问题清单 + 最近 200 行日志。
   * 现场出问题时不靠嘴描述，直接把这个文件发过来。
   */
  handle(IPC.APP_EXPORT_DIAGNOSTICS, () =>
    exportDiagnostics({
      userDataDir: ctx.paths.userDataDir,
      dbFile: ctx.paths.dbFile,
      health: healthSnapshot(),
      appInfo: appInfoSnapshot(),
      outDir: config.app.outputDir,
      logger: ctx.logger
    })
  )

  /** 一键备份数据库（.db/-wal/-shm 三件套） */
  handle(IPC.APP_BACKUP_DATABASE, () =>
    backupDatabase({
      userDataDir: ctx.paths.userDataDir,
      dbFile: ctx.paths.dbFile,
      outDir: config.app.outputDir,
      logger: ctx.logger
    })
  )

  /** 统一输出目录（诊断/备份/模拟打印都放这里），界面用来显示"文件去哪了" */
  handle(IPC.APP_OUTPUT_DIR, () => {
    const dir = resolveOutputDir({ outputDir: config.app.outputDir, ensure: true })
    return {
      dir,
      configured: config.app.outputDir || '',
      isDefault: !config.app.outputDir
    }
  })

  handle(IPC.SESSION_SET_OPERATOR, ({ operatorId }) => {
    if (operatorId === null || operatorId === undefined) {
      session.operator = null
      ctx.logger.info('操作员已退出登录')
      return { operator: null }
    }
    const op = repos.operators.listAll().find((o) => o.id === Number(operatorId))
    if (!op) throw notFound('操作员不存在')
    if (!op.is_enabled) throw badRequest('该操作员已停用')
    session.operator = { id: op.id, name: op.name, role: op.role }
    ctx.logger.info(`当前操作员: ${op.name}(${op.role})`)
    return { operator: session.operator }
  })

  handle(IPC.OPERATOR_LIST, () => repos.operators.listAll())

  handle(IPC.OPERATOR_SAVE, (payload = {}) => {
    const name = String(payload.name || '').trim()
    if (!name) throw badRequest('操作员名称不能为空')
    const data = {
      name,
      role: payload.role || 'cashier',
      is_enabled: payload.is_enabled === undefined ? 1 : payload.is_enabled
    }
    if (payload.password) data.pwd_hash = hashPassword(String(payload.password))
    const res = store.save('operator', { ...(payload.id ? { id: payload.id } : {}), ...data })
    return { id: res.id }
  })

  handle(IPC.OPERATOR_REMOVE, ({ id }) => repos.operators.remove(id))

  handle(IPC.OPERATOR_LOGIN, ({ name, password }) => {
    const op = repos.operators.byName(String(name || '').trim())
    if (!op) throw notFound('操作员不存在')
    if (!op.is_enabled) throw badRequest('该操作员已停用，请联系店长')
    if (hasPassword(op.pwd_hash)) {
      if (!verifyPassword(String(password || ''), op.pwd_hash)) {
        throw badRequest('口令错误，请重新输入')
      }
    } else if (password) {
      // 未设置口令的操作员，首次登录即设定口令
      store.update('operator', op.id, { pwd_hash: hashPassword(String(password)) })
    }
    repos.operators.touchLogin(op.id)
    session.operator = { id: op.id, name: op.name, role: op.role }
    ctx.logger.info(`操作员登录成功: ${op.name}`)
    return { operator: session.operator }
  })
}

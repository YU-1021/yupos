/**
 * 系统级通道：应用信息、健康自检、操作员会话。
 */

import { IPC } from './channels.js'
import { badRequest, notFound } from '../util/errors.js'
import { hashPassword, verifyPassword, hasPassword } from '../util/password.js'
import { formatDateTime } from '../util/time.js'
import { localIPv4 } from '../util/netinfo.js'
import { encodingAvailable } from '../print/encoding.js'

export function registerAppHandlers(handle, ctx) {
  const { repos, store, db, config, session } = ctx

  handle(IPC.APP_INFO, () => ({
    name: 'yupos',
    version: '0.1.0',
    shopName: config.app.shopName,
    machineNo: config.app.machineNo,
    dev: !!ctx.dev,
    platform: ctx.platform,
    net: { localIPv4: localIPv4(), hostname: ctx.net.hostname },
    paths: { userDataDir: ctx.paths.userDataDir, dbFile: ctx.paths.dbFile, logsDir: ctx.paths.logsDir },
    pay: ctx.pay.availability(),
    payMethods: ctx.pay.methodOptions(),
    printerEncoding: { encoding: 'GB18030', available: encodingAvailable() }
  }))

  handle(IPC.APP_HEALTH, () => {
    const dbHealth = db.health()
    return {
      ok: dbHealth.ok,
      database: dbHealth,
      migrations: { current: ctx.migrations.to, applied: ctx.migrations.applied },
      data: store.summary(),
      problems: [
        ...(dbHealth.ok ? [] : [`数据库异常: ${dbHealth.message}`]),
        ...ctx.pay.availability().problems,
        ...(encodingAvailable() ? [] : ['缺少 GB18030 编码器，中文小票可能乱码'])
      ],
      checkedAt: formatDateTime()
    }
  })

  handle(IPC.SESSION_GET, () => ({ operator: session.operator }))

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

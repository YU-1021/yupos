/**
 * 参数配置通道。
 *
 * 安全约定：微信 APIv2 密钥、证书内容等敏感项**只写不读**——
 * 读取时统一替换为 hasApiKey / hasCert 之类的布尔标记。
 */

import { IPC } from './channels.js'
import { normalizeMode, applyMode, APP_MODE_TEXT } from '@shared/config.mjs'
/** 允许通过设置页写入的键（点分路径 → 校验规则） */
const WRITABLE = {
  'app.shopName': { type: 'string', max: 40 },
  'app.shopPhone': { type: 'string', max: 30 },
  'app.machineNo': { type: 'string', max: 8 },
  'app.orderNoPrefix': { type: 'string', max: 3 },
  /** 诊断/备份/模拟打印的统一输出目录；留空 = <桌面>/yupos-诊断 */
  'app.outputDir': { type: 'string', max: 260 },
  /**
   * 运行模式。正常走 setting:setMode（会连带派生打印/支付开关），
   * 这里也允许，但改动后需重启才生效——界面上只提供 setMode。
   */
  'app.mode': { type: 'enum', values: ['prod', 'dev'] },
  'receipt.title': { type: 'string', max: 30 },
  'receipt.footer': { type: 'string', max: 60 },
  'receipt.paperCols': { type: 'enum', values: [32, 48] },
  'receipt.printTwoCopies': { type: 'boolean' },
  'kitchen.paperCols': { type: 'enum', values: [32, 48] },
  'kitchen.autoPrintOnOrder': { type: 'boolean' },
  'kitchen.printRemark': { type: 'boolean' },
  'printer.simulate': { type: 'boolean' },
  'printer.simulateDir': { type: 'string', max: 260 },
  'pay.defaultMode': { type: 'enum', values: ['micropay', 'static'] },
  'pay.enableQrPolling': { type: 'boolean' },
  'pay.allowReverseFallback': { type: 'boolean' },
  'pay.wxpay.enabled': { type: 'boolean' },
  'pay.wxpay.appid': { type: 'string', max: 32 },
  'pay.wxpay.mchId': { type: 'string', max: 32 },
  'pay.wxpay.deviceInfo': { type: 'string', max: 32 },
  'pay.wxpay.apiKey': { type: 'secret', max: 64 },
  'pay.wxpay.signType': { type: 'enum', values: ['MD5', 'HMAC-SHA256'] },
  'pay.wxpay.certFile': { type: 'string', max: 120 },
  'pay.wxpay.keyFile': { type: 'string', max: 120 },
  'pay.wxpay.spbillCreateIp': { type: 'string', max: 64 },
  'pay.wxpay.mock': { type: 'boolean' }
}

const SETTING_PREFIX = 'config.'

function getPath(obj, path) {
  return path.split('.').reduce((acc, key) => (acc === undefined || acc === null ? acc : acc[key]), obj)
}

function setPath(obj, path, value) {
  const keys = path.split('.')
  const last = keys.pop()
  let cursor = obj
  for (const key of keys) {
    if (typeof cursor[key] !== 'object' || cursor[key] === null) cursor[key] = {}
    cursor = cursor[key]
  }
  cursor[last] = value
}

function coerce(key, rule, value) {
  switch (rule.type) {
    case 'boolean':
      return value === true || value === 1 || value === '1' || value === 'true'
    case 'enum': {
      const n = rule.values[0] === 32 ? Number(value) : value
      return rule.values.includes(n) ? n : rule.values[0]
    }
    default: {
      const s = String(value ?? '')
      return rule.max ? s.slice(0, rule.max) : s
    }
  }
}

/** 从数据库覆盖层加载配置（现场改动持久化在 setting 表） */
export function loadOverrides(store) {
  const patch = {}
  for (const key of Object.keys(WRITABLE)) {
    const raw = store.getSetting(SETTING_PREFIX + key)
    if (raw === null || raw === undefined) continue
    let parsed = raw
    try {
      parsed = JSON.parse(raw)
    } catch {
      /* 保留字符串 */
    }
    setPath(patch, key, parsed)
  }
  return patch
}

export function registerSettingHandlers(handle, ctx) {
  const { store, config } = ctx

  /** 脱敏后的完整配置（含默认值，供设置页回显） */
  function publicConfig() {
    const snapshot = JSON.parse(JSON.stringify(config))
    const wx = snapshot.pay?.wxpay || {}
    wx.apiKey = ''
    wx.hasApiKey = Boolean(config.pay.wxpay.apiKey)
    wx.hasCert = Boolean(config.pay.wxpay.certFile)
    return snapshot
  }

  handle(IPC.SETTING_ALL, () => ({
    config: publicConfig(),
    raw: store.allSettings()
  }))

  handle(IPC.SETTING_GET, ({ key, fallback = null }) => {
    if (!key) return fallback
    return store.getSettingJson(key, fallback)
  })

  handle(IPC.SETTING_SET, ({ key, value }) => {
    const rule = WRITABLE[key]
    if (!rule) throw new Error(`不允许修改的配置项: ${key}`)
    const next = coerce(key, rule, value)
    // 密钥留空表示"不修改"，避免回显空值把已存密钥清掉
    if (rule.type === 'secret' && (next === '' || next === undefined)) {
      return { key, changed: false }
    }
    store.setSetting(SETTING_PREFIX + key, next)
    setPath(config, key, next)
    ctx.logger.info(`配置已更新: ${key}${rule.type === 'secret' ? '（已隐藏）' : ` = ${JSON.stringify(next)}`}`)
    return { key, value: rule.type === 'secret' ? '******' : next, changed: true }
  })

  /**
   * 切换运行模式（生产 / 模拟）——界面上唯一该用的入口。
   *
   * 之所以单独开一个通道而不是走 SETTING_SET('app.mode')：
   * 模式不是一个孤立字段，它要**连带派生**打印与支付的真实性开关。
   * 分散改那几个字段极易出现"以为在模拟、其实在真扣款"，
   * 因此这里改一处、applyMode 统一铺开，并返回派生结果供界面显示。
   */
  handle(IPC.SETTING_SET_MODE, ({ mode }) => {
    const next = normalizeMode(mode)
    store.setSetting(SETTING_PREFIX + 'app.mode', next)
    config.app.mode = next
    const state = applyMode(config)
    // 派生字段也持久化，保证"配置里看到的"与运行态一致
    store.setSetting(SETTING_PREFIX + 'pay.wxpay.mock', state.mock)
    store.setSetting(SETTING_PREFIX + 'printer.simulate', state.simulate)
    const text = APP_MODE_TEXT[state.mode]
    ctx.logger.warn(
      `运行模式已切换为 ${text}：打印=${state.simulate ? '写桌面 txt（不送真机）' : '送真实打印机'}，` +
        `支付=${state.mock ? '本地模拟（不产生真实扣款）' : '真实微信商户'}`
    )
    return {
      mode: state.mode,
      modeText: text,
      mock: state.mock,
      simulate: state.simulate,
      wxEnabled: state.wxEnabled,
      message: state.mock
        ? '已切换到模拟模式：不会真实扣款，小票写成桌面 txt'
        : '已切换到生产模式：将使用真实打印机与真实微信支付'
    }
  })

  /** 当前运行模式与派生状态（顶部状态栏 / 设置页显示用） */
  handle(IPC.SETTING_MODE, () => {
    const state = applyMode(config)
    return {
      mode: state.mode,
      modeText: APP_MODE_TEXT[state.mode],
      mock: state.mock,
      simulate: state.simulate,
      wxEnabled: state.wxEnabled,
      shopName: config.app.shopName,
      machineNo: config.app.machineNo
    }
  })

  /** 批量保存（设置页"保存"按钮一次提交多字段） */
  handle('setting:setMany', (payload = {}) => {
    const changed = []
    for (const [key, value] of Object.entries(payload)) {
      const rule = WRITABLE[key]
      if (!rule) continue
      const next = coerce(key, rule, value)
      if (rule.type === 'secret' && !next) continue
      store.setSetting(SETTING_PREFIX + key, next)
      setPath(config, key, next)
      changed.push(key)
    }
    ctx.logger.info(`批量配置更新 ${changed.length} 项: ${changed.join(', ')}`)
    return { changed, config: publicConfig() }
  })

  /** 恢复出厂默认（不清空数据库，仅重置配置覆盖层） */
  handle('setting:reset', () => {
    const cleared = store.deleteSettingsByPrefix(SETTING_PREFIX)
    ctx.logger.warn(`已清除 ${cleared} 项配置覆盖，重启后生效`)
    return { cleared }
  })

  return { loadOverrides, publicConfig, WRITABLE }
}

/**
 * 应用级配置：门店信息、小票标题、纸张、微信支付开关与轮询参数。
 *
 * 读取顺序（后者覆盖前者）：
 *   1. 内置默认值
 *   2. <项目根>/config/app.config.json            （打包后为 resources/config/… 或随包 config/…）
 *   3. <userData>/config/app.config.json          （现场可改，不改安装目录）
 *   4. 环境变量                                   （仅开发调试用）
 */

import fs from 'node:fs'
import path from 'node:path'

/** 付款码支付轮询参数（需求：间隔 3 秒，总时长不超过 45 秒） */
export const MICROPAY_POLL = {
  intervalMs: 3000,
  timeoutMs: 45000,
  /** 撤销前的最短等待，微信文档要求"支付后至少 15s 再撤销" */
  reverseMinDelayMs: 15000
}

/** 静态码（主扫）轮询参数：仅用于界面提示，最终由收银员人工确认 */
export const STATIC_PAY_POLL = {
  intervalMs: 3000,
  timeoutMs: 120000
}

export const DEFAULT_CONFIG = {
  app: {
    shopName: '大排档',
    shopPhone: '',
    machineNo: '01',
    /** 单号前缀，实际单号 = 前缀 + yyyyMMdd + 4 位流水 */
    orderNoPrefix: 'Y',
    /**
     * 运行模式（生产 / 模拟）——**唯一开关**。
     *
     *   'prod' 生产：真实打印机 + 真实微信支付
     *   'dev'  模拟：不碰真实设备与真实扣款（小票写成桌面 txt，支付走本地假通道）
     *
     * 下面三个字段由本模式派生（见 applyMode）：
     *   pay.wxpay.mock / pay.wxpay.enabled / printer.simulate
     * 只手改那三个字段会造成"以为在模拟、其实在真扣款"，所以界面上只暴露本开关。
     *
     * 重要：模式**不隔离数据**。菜单、订单、操作员在两种模式下完全相同，
     * 切换模式不需要迁移、也不会看不到历史单。
     */
    mode: 'prod',
    /**
     * 输出目录：诊断信息、数据备份、模拟打印小票都放这里。
     * 留空 = <桌面>/yupos-诊断。
     * 之所以留这个设置项：现场不希望往桌面根目录散落文件时可直接改路径。
     */
    outputDir: ''
  },
  receipt: {
    title: '消费小票',
    footer: '谢谢光临，欢迎再次光临！',
    /** 58mm=32 列，80mm=48 列 */
    paperCols: 32,
    printTwoCopies: false
  },
  kitchen: {
    /** 厨房单纸张列数 */
    paperCols: 32,
    /** 是否在下单后自动打印厨房单 */
    autoPrintOnOrder: true,
    /** 厨房单是否打印菜品备注 */
    printRemark: true
  },
  printer: {
    /**
     * 模拟打印：不送真实打印机，而是把内容写成本地 txt 文件，
     * 用于没接打印机时验证小票内容与 ESC/POS 字节是否正确。
     * 输出到 simulateDir（留空=当前用户桌面）下的 yupos-模拟打印 文件夹。
     */
    simulate: false,
    simulateDir: ''
  },
  pay: {
    /** 全局收款模式：micropay=付款码被扫 / static=静态码主扫人工确认 */
    defaultMode: 'static',
    /** 是否允许在静态码模式下自动检测到账（仅提示，不自动改单） */
    enableQrPolling: true,
    /** 缺少证书时撤销订单是否降级为人工处理（强烈建议 true） */
    allowReverseFallback: true,
    wxpay: {
      enabled: false,
      apiBase: 'https://api.mch.weixin.qq.com',
      apiBaseStandby: 'https://api2.mch.weixin.qq.com',
      appid: '',
      mchId: '',
      deviceInfo: '',
      /** APIv2 密钥（32 位），仅本机保存 */
      apiKey: '',
      signType: 'HMAC-SHA256',
      /** 证书文件名，相对 cert 目录；仅撤销/退款接口需要 */
      certFile: 'apiclient_cert.pem',
      keyFile: 'apiclient_key.pem',
      /** 调用接口的机器出口 IP；留空则启动时自动探测 */
      spbillCreateIp: '',
      /** 无真实商户号时走本地模拟，便于开发与验收 */
      mock: false
    }
  }
}

/**
 * 兼容旧配置：早期没有 app.mode，模拟与否只写在 pay.wxpay.mock / printer.simulate 里。
 * 若用户从未设置过 mode，但历史上开过模拟开关，则按模拟模式接管，
 * 避免升级后"突然开始真扣款/真打印"。
 *
 * @param {object} config
 * @param {string|undefined} explicitMode 显式设置过（配置或 setting 表）的 mode
 * @returns {string} 推断出的 mode
 */
export function inferMode(config, explicitMode) {
  if (explicitMode === APP_MODE.PROD || explicitMode === APP_MODE.DEV) return explicitMode
  if (config?.pay?.wxpay?.mock === true || config?.printer?.simulate === true) return APP_MODE.DEV
  return APP_MODE.PROD
}

/** 按运行模式取值 */
export const APP_MODE = { PROD: 'prod', DEV: 'dev' }

export const APP_MODE_TEXT = { prod: '生产模式', dev: '模拟模式' }

/** 归一化模式值：只认 prod/dev，其余按生产处理（安全默认） */
export function normalizeMode(value) {
  return value === APP_MODE.DEV ? APP_MODE.DEV : APP_MODE.PROD
}

/**
 * 按运行模式统一派生"用不用真实设备/支付"。
 *
 * 之所以集中在一处：这几个开关分散设置时极易出现
 * "以为在模拟模式，实际打了真单/扣了真钱"，或反之。
 *
 * @param {object} config 会被就地修改
 * @returns {{ mode:string, mock:boolean, simulate:boolean, wxEnabled:boolean }}
 */
export function applyMode(config) {
  const mode = normalizeMode(config?.app?.mode)
  const dev = mode === APP_MODE.DEV
  config.app.mode = mode

  // 支付：模拟模式下不启用真实商户、走本地假通道
  if (config.pay?.wxpay) {
    config.pay.wxpay.mock = dev
    config.pay.wxpay.enabled = !dev
  }
  // 打印：模拟模式下不送真机，写成桌面 txt
  if (config.printer) {
    config.printer.simulate = dev
  }

  return {
    mode,
    mock: dev,
    simulate: dev,
    wxEnabled: !dev
  }
}

function isPlainObject(v) {
  return v !== null && typeof v === 'object' && !Array.isArray(v)
}

/** 深合并：source 覆盖 target，但缺失字段保留 */
export function mergeConfig(target, source) {
  const out = { ...target }
  for (const [key, value] of Object.entries(source || {})) {
    if (isPlainObject(value) && isPlainObject(out[key])) {
      out[key] = mergeConfig(out[key], value)
    } else if (value !== undefined) {
      out[key] = value
    }
  }
  return out
}

function readJsonIfExists(file, logger) {
  try {
    if (!fs.existsSync(file)) return null
    const raw = fs.readFileSync(file, 'utf8')
    return JSON.parse(raw)
  } catch (err) {
    logger?.warn(`配置文件解析失败，已忽略: ${file}`, err.message)
    return null
  }
}

function fromEnv(base) {
  const env = process.env
  const cfg = mergeConfig(base, {})
  const setIf = (v, apply) => {
    if (v !== undefined && v !== '') apply(v)
  }
  setIf(env.YUPOS_SHOP_NAME, (v) => (cfg.app.shopName = v))
  setIf(env.YUPOS_MACHINE_NO, (v) => (cfg.app.machineNo = v))
  setIf(env.YUPOS_PAY_MODE, (v) => (cfg.pay.defaultMode = v))
  setIf(env.YUPOS_WX_APPID, (v) => (cfg.pay.wxpay.appid = v))
  setIf(env.YUPOS_WX_MCHID, (v) => (cfg.pay.wxpay.mchId = v))
  setIf(env.YUPOS_WX_APIKEY, (v) => (cfg.pay.wxpay.apiKey = v))
  setIf(env.YUPOS_WX_DEVICE, (v) => (cfg.pay.wxpay.deviceInfo = v))
  if (env.YUPOS_WX_MOCK === '1' || env.YUPOS_WX_MOCK === 'true') cfg.app.mode = APP_MODE.DEV
  if (env.YUPOS_APP_MODE) cfg.app.mode = normalizeMode(env.YUPOS_APP_MODE)
  return cfg
}

/**
 * @param {{ configDir?: string, userConfigDir?: string, logger?: object, env?: object }} opts
 */
export function loadConfig(opts = {}) {
  const { configDir, userConfigDir, logger } = opts
  let cfg = mergeConfig(DEFAULT_CONFIG, {})

  if (configDir) {
    cfg = mergeConfig(cfg, readJsonIfExists(path.join(configDir, 'app.config.json'), logger) || {})
  }
  if (userConfigDir) {
    cfg = mergeConfig(cfg, readJsonIfExists(path.join(userConfigDir, 'app.config.json'), logger) || {})
  }
  if (opts.env !== false) cfg = fromEnv(cfg)
  return cfg
}

/** 生成一份现场可编辑的配置模板（不覆盖已存在文件） */
export function writeConfigTemplate(file, cfg) {
  if (fs.existsSync(file)) return false
  fs.mkdirSync(path.dirname(file), { recursive: true })
  fs.writeFileSync(file, JSON.stringify(cfg, null, 2), 'utf8')
  return true
}

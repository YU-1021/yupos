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
    orderNoPrefix: 'Y'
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
  if (env.YUPOS_WX_MOCK === '1' || env.YUPOS_WX_MOCK === 'true') cfg.pay.wxpay.mock = true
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

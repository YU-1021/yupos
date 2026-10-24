/**
 * 微信支付 v2 客户端（普通商户）。
 * 覆盖本项目需要的 4 个接口：
 *   /pay/micropay        付款码支付（被扫）
 *   /pay/unifiedorder    统一下单（NATIVE，用于静态码出码）
 *   /pay/orderquery      查询订单（主动轮询，无公网回调）
 *   /secapi/pay/reverse  撤销订单（需双向证书）
 *
 * 所有接口均为 HTTPS + XML，签名见 sign.js。
 * 文档：https://pay.weixin.qq.com/doc/v2/merchant/llms.txt
 */

import { buildXml, parseXml } from './xml.js'
import { buildSignSource, signSource, verifyV2, SIGN_TYPE_HMAC } from './sign.js'
import { postText } from './http.js'
import { nonceStr } from '../util/ids.js'
import { AppError, payConfigError } from '../util/errors.js'
import { ERROR_CODES } from '@shared/ipc-contract.mjs'


const ENDPOINTS = {
  micropay: '/pay/micropay',
  unifiedorder: '/pay/unifiedorder',
  orderquery: '/pay/orderquery',
  reverse: '/secapi/pay/reverse'
}

/** 明确的"支付确认失败"错误码：不应进入轮询重试 */
export const DEFINITE_FAIL_CODES = new Set([
  'PARAM_ERROR',
  'ORDERPAID',
  'NOAUTH',
  'AUTHCODEEXPIRE',
  'NOTENOUGH',
  'NOTSUPORTCARD',
  'ORDERCLOSED',
  'ORDERREVERSED',
  'AUTH_CODE_ERROR',
  'AUTH_CODE_INVALID',
  'XML_FORMAT_ERROR',
  'REQUIRE_POST_METHOD',
  'SIGNERROR',
  'LACK_PARAMS',
  'NOT_UTF8',
  'BUYER_MISMATCH',
  'APPID_NOT_EXIST',
  'MCHID_NOT_EXIST',
  'OUT_TRADE_NO_USED',
  'APPID_MCHID_NOT_MATCH',
  'INVALID_REQUEST',
  'TRADE_ERROR'
])

/** "支付结果未知"错误码：必须立即转查询 */
export const UNKNOWN_RESULT_CODES = new Set(['SYSTEMERROR', 'BANKERROR', 'USERPAYING'])

const ERR_CODE_TEXT = {
  SYSTEMERROR: '微信支付系统超时，正在确认支付结果',
  PARAM_ERROR: '请求参数有误，请联系技术支持',
  ORDERPAID: '该订单号已支付，请勿重复收款',
  NOAUTH: '商户未开通付款码支付权限',
  AUTHCODEEXPIRE: '顾客付款码已过期，请顾客刷新后重新扫码',
  NOTENOUGH: '顾客余额不足，请更换支付方式',
  NOTSUPORTCARD: '该银行卡不支持此支付方式，请顾客换卡',
  ORDERCLOSED: '订单已关闭，请重新下单',
  ORDERREVERSED: '订单已撤销，请重新收款',
  BANKERROR: '银行系统异常，正在确认支付结果',
  USERPAYING: '顾客正在输入支付密码',
  AUTH_CODE_ERROR: '付款码错误，请重新扫码',
  AUTH_CODE_INVALID: '所扫条码不是微信付款码，请确认',
  SIGNERROR: '签名校验失败，请检查商户 API 密钥',
  LACK_PARAMS: '缺少必要参数，请检查商户配置',
  OUT_TRADE_NO_USED: '商户订单号重复，请勿重复提交',
  APPID_MCHID_NOT_MATCH: 'appid 与商户号不匹配，请检查商户配置',
  INVALID_REQUEST: '无效请求，请检查商户权限与频率限制',
  TRADE_ERROR: '交易失败，请确认顾客账号状态',
  REVERSE_EXPIRE: '订单超过 7 天撤销有效期，请改用退款'
}

export function errCodeText(code, fallback) {
  return ERR_CODE_TEXT[code] || fallback || '微信支付返回未知错误'
}

/** 付款码格式校验：18 位纯数字，前缀 10~15 */
export function validateAuthCode(authCode) {
  const v = String(authCode || '').trim()
  if (!/^\d{18}$/.test(v)) return { ok: false, message: '付款码应为 18 位数字，请重新扫描' }
  if (!/^(1[0-5])/.test(v)) return { ok: false, message: '这不是微信付款码，请确认顾客出示的条码' }
  return { ok: true, value: v }
}

export class WxPayClient {
  /**
   * @param {object} opts
   * @param {object} opts.config  config.pay.wxpay
   * @param {object} opts.logger
   * @param {(entry:object)=>void} [opts.onLog] 请求留痕回调（写 pay_log）
   */
  constructor({ config, logger, onLog } = {}) {
    this.config = config || {}
    this.logger = logger
    this.onLog = onLog
  }

  get mock() {
    return !!this.config.mock
  }

  get signType() {
    return this.config.signType || SIGN_TYPE_HMAC
  }

  get apiBase() {
    return this.config.apiBase || 'https://api.mch.weixin.qq.com'
  }

  /** 配置完整性检查 */
  assertConfigured() {
    if (this.mock) return
    const missing = []
    if (!this.config.appid) missing.push('appid')
    if (!this.config.mchId) missing.push('mch_id')
    if (!this.config.apiKey) missing.push('apiKey(APIv2密钥)')
    if (missing.length) {
      throw payConfigError(`微信支付未配置完整，缺少：${missing.join('、')}`)
    }
  }

  /** 组装公共参数 */
  commonParams() {
    return {
      appid: this.config.appid,
      mch_id: this.config.mchId,
      nonce_str: nonceStr(32),
      sign_type: this.signType,
      ...(this.config.deviceInfo ? { device_info: this.config.deviceInfo } : {})
    }
  }

  /**
   * 发起一次 v2 请求。
   * @param {keyof typeof ENDPOINTS} api
   * @param {Record<string, unknown>} bizParams 业务参数（不含公共参数与 sign）
   * @param {{ timeoutMs?: number, useStandby?: boolean }} [opts]
   * @returns {Promise<Record<string,string>>}
   */
  async request(api, bizParams = {}, opts = {}) {
    this.assertConfigured()
    const params = { ...this.commonParams(), ...bizParams }
    const sign = signSource(buildSignSource(params), this.config.apiKey, this.signType)
    const payload = { ...params, sign }
    const xml = buildXml(payload)

    if (this.mock) {
      const { mockRequest } = await import('./mock.mjs')
      const result = await mockRequest(api, params)
      this._log({ api, outTradeNo: params.out_trade_no, requestXml: xml, response: result, httpStatus: 200, costMs: 1 })
      return result
    }

    const base = opts.useStandby ? this.config.apiBaseStandby || this.apiBase : this.apiBase
    const url = `${base}${ENDPOINTS[api]}`
    const { status, text, costMs } = await postText(url, xml, { timeoutMs: opts.timeoutMs ?? 10000 })

    let result
    try {
      result = parseXml(text)
    } catch (err) {
      this._log({ api, outTradeNo: params.out_trade_no, requestXml: xml, responseXml: text, httpStatus: status, costMs, ok: false })
      throw new AppError(ERROR_CODES.PAY_NETWORK_ERROR, '微信支付返回报文解析失败', { detail: text?.slice(0, 500) })
    }

    this._log({
      api,
      outTradeNo: params.out_trade_no,
      requestXml: xml,
      responseXml: text,
      response: result,
      httpStatus: status,
      costMs,
      ok: result.return_code === 'SUCCESS',
      errCode: result.err_code
    })

    if (!result.return_code) {
      throw new AppError(ERROR_CODES.PAY_NETWORK_ERROR, '微信支付未返回有效结果', { detail: text?.slice(0, 300) })
    }
    // 返回结果同样校验签名（SIGN 为空时仅告警，兼容个别代理改包场景）
    if (result.return_code === 'SUCCESS' && result.sign) {
      if (!verifyV2(result, this.config.apiKey, result.sign_type || this.signType)) {
        this.logger?.warn(`微信支付返回签名校验未通过: ${api}`)
      }
    }
    return result
  }

  _log(entry) {
    try {
      this.onLog?.(entry)
    } catch (err) {
      this.logger?.warn('支付日志落库失败:', err?.message)
    }
  }

  // ───────────────────────── 业务接口 ─────────────────────────

  /** 付款码支付（被扫） */
  micropay({
    outTradeNo,
    totalFeeCent,
    body,
    authCode,
    spbillCreateIp,
    attach,
    timeExpire,
    timeoutMs = 10000
  }) {
    return this.request(
      'micropay',
      {
        out_trade_no: outTradeNo,
        total_fee: Math.round(totalFeeCent),
        body: String(body || '餐饮消费').slice(0, 127),
        auth_code: authCode,
        spbill_create_ip: spbillCreateIp,
        ...(attach ? { attach } : {}),
        ...(timeExpire ? { time_expire: timeExpire } : {})
      },
      { timeoutMs }
    )
  }

  /** 统一下单（NATIVE）：返回 code_url 供本地渲染二维码 */
  unifiedorder({ outTradeNo, totalFeeCent, body, spbillCreateIp, attach, timeExpire, timeoutMs = 10000 }) {
    return this.request(
      'unifiedorder',
      {
        out_trade_no: outTradeNo,
        total_fee: Math.round(totalFeeCent),
        body: String(body || '餐饮消费').slice(0, 127),
        trade_type: 'NATIVE',
        spbill_create_ip: spbillCreateIp,
        ...(attach ? { attach } : {}),
        ...(timeExpire ? { time_expire: timeExpire } : {})
      },
      { timeoutMs }
    )
  }

  /** 查询订单（主动轮询的核心） */
  orderQuery({ outTradeNo, transactionId, timeoutMs = 8000 }) {
    if (!outTradeNo && !transactionId) {
      throw new AppError(ERROR_CODES.BAD_REQUEST, '查询订单必须提供 out_trade_no 或 transaction_id')
    }
    return this.request(
      'orderquery',
      {
        ...(transactionId ? { transaction_id: transactionId } : {}),
        ...(outTradeNo ? { out_trade_no: outTradeNo } : {})
      },
      { timeoutMs }
    )
  }

  /** 撤销订单（需双向证书） */
  reverse({ outTradeNo, transactionId, timeoutMs = 10000 }) {
    return this.request(
      'reverse',
      {
        ...(transactionId ? { transaction_id: transactionId } : {}),
        ...(outTradeNo ? { out_trade_no: outTradeNo } : {})
      },
      { timeoutMs }
    )
  }
}

export { ENDPOINTS }

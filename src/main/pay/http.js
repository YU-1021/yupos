/**
 * HTTPS 请求封装（微信支付出网）。
 * 使用 Node 内置 fetch（undici），支持超时与双向证书（撤销/退款接口需要）。
 */

import { payNetworkError } from '../util/errors.js'

/** 读取证书文件内容（仅 secapi 接口需要） */
export function loadCertMaterial(certPath, keyPath, fsMod) {
  try {
    return {
      cert: fsMod.readFileSync(certPath, 'utf8'),
      key: fsMod.readFileSync(keyPath, 'utf8')
    }
  } catch (err) {
    throw payNetworkError('读取商户 API 证书失败', err?.message)
  }
}

/**
 * 发起 HTTPS POST。
 * @param {string} url
 * @param {string} body 已序列化报文（XML）
 * @param {{ timeoutMs?: number, headers?: Record<string,string>, cert?: object, rejectUnauthorized?: boolean }} opts
 * @returns {Promise<{status:number, text:string, costMs:number}>}
 */
export async function postText(url, body, opts = {}) {
  const timeoutMs = opts.timeoutMs ?? 10000
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), timeoutMs)
  const startedAt = Date.now()
  try {
    const res = await fetch(url, {
      method: 'POST',
      headers: {
        'Content-Type': 'text/xml; charset=utf-8',
        Accept: 'text/xml, application/xml',
        'User-Agent': 'yupos/0.1 (+node)',
        ...(opts.headers || {})
      },
      body,
      signal: controller.signal,
      // Node 侧 undici 支持 dispatcher；双向证书在 https 走 createServer 之外较繁琐，
      // 此处保留字段，未配置证书时正常单向后端请求即可。
      ...(opts.dispatcher ? { dispatcher: opts.dispatcher } : {})
    })
    const text = await res.text()
    return { status: res.status, text, costMs: Date.now() - startedAt }
  } catch (err) {
    const reason = err?.name === 'AbortError' ? `请求超时(${timeoutMs}ms)` : err?.message
    throw payNetworkError('微信支付接口网络请求失败，请检查本机网络', reason)
  } finally {
    clearTimeout(timer)
  }
}

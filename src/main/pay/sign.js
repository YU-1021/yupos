/**
 * 微信支付 v2 签名（MD5 / HMAC-SHA256）与 RSA-SHA256 证书签名。
 * 规范来源：https://pay.weixin.qq.com/doc/v2/merchant/4011985891.md
 *
 * 第一步：所有非空参数按参数名 ASCII 字典序升序排列，拼成 key1=value1&key2=value2…
 * 第二步：末尾拼接 &key=<APIv2密钥>，做 MD5 或 HMAC-SHA256，结果转大写。
 */

import crypto from 'node:crypto'

const SIGN_TYPE_MD5 = 'MD5'
const SIGN_TYPE_HMAC = 'HMAC-SHA256'

/** 过滤空值 → 字典序 → 拼串 */
export function buildSignSource(params, exclude = ['sign']) {
  return Object.keys(params)
    .filter((k) => !exclude.includes(k))
    .filter((k) => {
      const v = params[k]
      return v !== null && v !== undefined && String(v) !== ''
    })
    .sort()
    .map((k) => `${k}=${params[k]}`)
    .join('&')
}

/** 生成 sign（大写十六进制） */
export function signV2(params, apiKey, signType = SIGN_TYPE_HMAC) {
  const source = buildSignSource(params)
  return signSource(source, apiKey, signType)
}

/** 对已拼好的 stringA 追加 &key= 后签名 */
export function signSource(source, apiKey, signType = SIGN_TYPE_HMAC) {
  const temp = `${source}&key=${apiKey}`
  if (String(signType).toUpperCase() === SIGN_TYPE_MD5) {
    return crypto.createHash('md5').update(temp, 'utf8').digest('hex').toUpperCase()
  }
  return crypto.createHmac('sha256', apiKey).update(temp, 'utf8').digest('hex').toUpperCase()
}

/** 校验微信返回/回调报文的签名 */
export function verifyV2(params, apiKey, signType) {
  const received = params?.sign
  if (!received) return false
  const expected = signV2(params, apiKey, signType || params.sign_type || SIGN_TYPE_HMAC)
  const a = Buffer.from(String(expected).toUpperCase())
  const b = Buffer.from(String(received).toUpperCase())
  return a.length === b.length && crypto.timingSafeEqual(a, b)
}

/**
 * 双向证书请求的签名（撤销 / 退款等 secapi 接口）。
 * 待签串 = 请求方法\nURL路径?查询串\ntimeStamp\nnonceStr\nbody\n
 */
export function signRequestWithCert({ method, urlPath, query = '', body = '', privateKey }) {
  const timestamp = Math.floor(Date.now() / 1000).toString()
  const nonce = crypto.randomBytes(16).toString('hex')
  const message = `${method.toUpperCase()}\n${urlPath}${query ? `?${query}` : ''}\n${timestamp}\n${nonce}\n${body}\n`
  const signature = crypto.createSign('RSA-SHA256').update(message, 'utf8').sign(privateKey, 'base64')
  return { timestamp, nonce, signature, message }
}

export { SIGN_TYPE_MD5, SIGN_TYPE_HMAC }

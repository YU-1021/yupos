/**
 * 极简 XML 编解码（微信支付 v2 接口用）。
 * 仅覆盖微信支付报文形态：单层根节点 <xml>，值为文本或 CDATA，值内允许 & < > 转义。
 * 不引入 fast-xml-parser 等依赖，减少供应链面。
 */

const ESCAPE_MAP = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&apos;' }
const UNESCAPE_MAP = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ' }

export function escapeXml(value) {
  if (value === null || value === undefined) return ''
  return String(value).replace(/[&<>"']/g, (c) => ESCAPE_MAP[c])
}

export function unescapeXml(value) {
  return String(value).replace(/&(#x?[0-9a-fA-F]+|[a-zA-Z]+);/g, (match, entity) => {
    if (entity[0] === '#') {
      const code =
        entity[1] === 'x' || entity[1] === 'X'
          ? parseInt(entity.slice(2), 16)
          : parseInt(entity.slice(1), 10)
      return Number.isFinite(code) ? String.fromCodePoint(code) : match
    }
    return UNESCAPE_MAP[entity] ?? match
  })
}

/**
 * 对象 → 微信 v2 报文。
 * 值统一用 CDATA 包裹，规避特殊字符问题；null/undefined 字段写出空 CDATA。
 * @param {Record<string, unknown>} obj
 */
export function buildXml(obj) {
  const body = Object.entries(obj)
    .map(([key, value]) => {
      const text = value === null || value === undefined ? '' : String(value)
      const safe = text.replace(/]]>/g, ']]]]><![CDATA[>')
      return `<${key}><![CDATA[${safe}]]></${key}>`
    })
    .join('')
  return `<xml>${body}</xml>`
}

/**
 * 微信 v2 报文 → 对象（仅取根节点下的直接子节点）
 * @param {string} xml
 * @returns {Record<string, string>}
 */
export function parseXml(xml) {
  const text = String(xml || '').trim()
  const result = {}
  if (!text) return result
  const root = /<xml[^>]*>([\s\S]*)<\/xml>/i.exec(text)
  const inner = root ? root[1] : text
  const re = /<([A-Za-z_][\w.\-]*)\s*(?:\/>|>([\s\S]*?)<\/\1>)/g
  let m
  while ((m = re.exec(inner)) !== null) {
    const key = m[1]
    const raw = m[2] ?? ''
    result[key] = unescapeXml(raw.replace(/<!\[CDATA\[([\s\S]*?)\]\]>/g, '$1').trim())
  }
  return result
}

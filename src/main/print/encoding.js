/**
 * 文本编码工具。
 *
 * 中文热敏打印机普遍按 GB18030/GBK 解析字节流，直接发 UTF-8 会出乱码。
 * Node 内置只有解码器（TextDecoder 支持 gb18030）、没有编码器，
 * 因此这里依赖 iconv-lite（纯 JS，无需原生编译，可安全打包）。
 * 若该依赖缺失则退回 UTF-8 并告警一次，保证程序不崩。
 */

import iconv from 'iconv-lite'

export const DEFAULT_ENCODING = 'GB18030'

let warned = false

/**
 * 将文本编码为打印机可识别的字节。
 * @param {string} text
 * @param {{ encoding?: string, newline?: boolean }} [opts]
 * @returns {Buffer}
 */
export function encodeText(text, opts = {}) {
  const encoding = opts.encoding || DEFAULT_ENCODING
  const value = String(text ?? '') + (opts.newline ? '\n' : '')
  try {
    return iconv.encode(value, encoding)
  } catch (err) {
    if (!warned) {
      warned = true
      console.warn(`[print] 编码 ${encoding} 不可用，已回退 UTF-8：${err?.message}`)
    }
    return Buffer.from(value, 'utf8')
  }
}

/** 打印机的实际编码是否可用（用于启动自检提示） */
export function encodingAvailable(encoding = DEFAULT_ENCODING) {
  return iconv.encodingExists(encoding)
}

export function listEncodings() {
  return ['GB18030', 'GBK', 'UTF-8', 'BIG5']
}

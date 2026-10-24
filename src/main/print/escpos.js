/**
 * ESC/POS 指令集（子集）。
 *
 * 设计：把指令与排版组合成"打印节点"数组（Line / Feed / Cut / Barcode …），
 * 由 raw.windows.js 统一投递。这样前台小票、厨房单、测试页复用同一套构建逻辑，
 * 未来换用 SDK 或网络打印机时只需替换投递层。
 *
 * 参考：example/xiyin-cashier-front-end-client-master/electron/escposPrinter.js
 */

import { encodeText } from './encoding.js'

export const ESC = 0x1b
export const GS = 0x1d
export const FS = 0x1c

export const CMD = {
  INIT: Buffer.from([ESC, 0x40]),
  CN_ON: Buffer.from([FS, 0x26]), // 开启汉字模式
  CUT_FULL: Buffer.from([GS, 0x56, 0x41, 0x00]),
  CUT_HALF: Buffer.from([GS, 0x56, 0x42, 0x00]),
  CASH_DRAWER_2: Buffer.from([ESC, 0x70, 0x00, 0x19, 0xfa]),
  CASH_DRAWER_5: Buffer.from([ESC, 0x70, 0x01, 0x19, 0xfa])
}

export const ALIGN = { left: 0, center: 1, right: 2 }

export const align = (n) => Buffer.from([ESC, 0x61, n & 0x03])
/** GS ! n：bit0-2 高倍-1，bit4-6 宽倍-1。0x00 正常 / 0x01 双高 / 0x10 双宽 / 0x11 双倍 */
export const textSize = (n) => Buffer.from([GS, 0x21, n & 0xff])
export const bold = (on) => Buffer.from([ESC, 0x45, on ? 1 : 0])
export const feed = (n = 1) => Buffer.alloc(Math.max(1, Math.min(8, n)), 0x0a)

/** 编码为 GB18030 字节（中文热敏打印机通用） */
export function enc(text, { encoding = 'GB18030', newline = false } = {}) {
  return encodeText(text, { encoding, newline })
}

/** 当前行对齐 */
export function line(text, { align: a = ALIGN.left, size = 0x00, boldOn = false, encoding } = {}) {
  const parts = [align(a)]
  if (size) parts.push(textSize(size))
  if (boldOn) parts.push(bold(true))
  parts.push(enc(text, { encoding, newline: true }))
  if (boldOn) parts.push(bold(false))
  if (size) parts.push(textSize(0))
  return parts
}

export const divider = (cols = 32, ch = '-') => line(ch.repeat(cols))

/**
 * Code128 条码（Function2 格式）
 * 必须带 {B 前缀，多数热敏打印机不带前缀会静默跳过。
 */
export function barcode128(content, { height = 60, width = 2, hri = 2 } = {}) {
  const ascii = String(content || '').replace(/[^\x20-\x7e]/g, '').slice(0, 30)
  if (!ascii) return []
  const data = Buffer.concat([Buffer.from('{B', 'ascii'), Buffer.from(ascii, 'ascii')])
  return [
    Buffer.from([GS, 0x68, height]),
    Buffer.from([GS, 0x77, width]),
    Buffer.from([GS, 0x48, hri]),
    Buffer.from([GS, 0x6b, 0x49, data.length]),
    data
  ]
}

// ─────────────────────────── 排版工具 ───────────────────────────

/** 字符显示宽度：CJK / 全角 = 2，其余 = 1 */
export function displayWidth(text) {
  let w = 0
  for (const ch of String(text ?? '')) {
    w += /[\u1100-\u115F\u2E80-\uA4CF\uAC00-\uD7A3\uF900-\uFAFF\uFE30-\uFE4F\uFF00-\uFF60\uFFE0-\uFFE6]/.test(ch)
      ? 2
      : 1
  }
  return w
}

export function truncateToWidth(text, width) {
  const s = String(text ?? '')
  let w = 0
  let i = 0
  for (const ch of s) {
    const cw = displayWidth(ch)
    if (w + cw > width) break
    w += cw
    i += ch.length
  }
  return s.slice(0, i)
}

export function padRight(text, width) {
  const t = truncateToWidth(text, width)
  return t + ' '.repeat(Math.max(0, width - displayWidth(t)))
}

export function padLeft(text, width) {
  const t = truncateToWidth(text, width)
  return ' '.repeat(Math.max(0, width - displayWidth(t))) + t
}

export function padCenter(text, width) {
  const t = truncateToWidth(text, width)
  const space = Math.max(0, width - displayWidth(t))
  const left = Math.floor(space / 2)
  return ' '.repeat(left) + t + ' '.repeat(space - left)
}

/**
 * 两列排版（左说明 + 右数值），宽度按显示宽度计算。
 * 中文菜品名与数字混排时不会错位，这是 58mm 小票是否"整齐"的关键。
 */
export function twoCols(left, right, width) {
  const r = String(right ?? '')
  const rw = displayWidth(r)
  const lw = Math.max(0, width - rw)
  return padRight(left, lw) + r
}

/** 三列：名称 / 数量 / 金额 */
export function threeCols(name, qty, amount, width) {
  const qw = 5
  const aw = 10
  const nw = Math.max(4, width - qw - aw)
  return padRight(name, nw) + padLeft(qty, qw) + padLeft(amount, aw)
}

/** 金额显示：分 → '12.00' */
export function money(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

// ─────────────────────────── 文档构建 ───────────────────────────

export class EscposBuilder {
  constructor({ paperCols = 32 } = {}) {
    this.cols = paperCols
    this.nodes = []
    this.nodes.push(CMD.INIT, CMD.CN_ON)
  }

  /** 原始字节 */
  raw(buffer) {
    if (buffer?.length) this.nodes.push(buffer)
    return this
  }

  /** 文本行 */
  text(text, opts = {}) {
    this.nodes.push(...line(text, opts))
    return this
  }

  /** 居中大字标题（常用于"厨房单"/"消费小票"） */
  title(text, { size = 0x11 } = {}) {
    return this.text(text, { align: ALIGN.center, size, boldOn: true })
  }

  center(text) {
    return this.text(text, { align: ALIGN.center })
  }

  right(text) {
    return this.text(text, { align: ALIGN.right })
  }

  /** 双列行 */
  kv(left, right, opts = {}) {
    return this.text(twoCols(left, right, this.cols), opts)
  }

  /** 菜品行：名称 / 数量 / 金额 */
  item(name, qty, amount, opts = {}) {
    return this.text(threeCols(name, qty, amount, this.cols), opts)
  }

  divider(ch = '-') {
    return this.text(ch.repeat(this.cols))
  }

  blank(n = 1) {
    this.nodes.push(feed(n))
    return this
  }

  barcode(content, opts) {
    this.nodes.push(...barcode128(content, opts))
    return this
  }

  cut(mode = 0) {
    this.nodes.push(mode === 1 ? CMD.CUT_HALF : CMD.CUT_FULL)
    return this
  }

  drawer(pin = 0) {
    this.nodes.push(pin === 1 ? CMD.CASH_DRAWER_5 : CMD.CASH_DRAWER_2)
    return this
  }

  build() {
    return Buffer.concat(this.nodes)
  }
}

export function createBuilder(opts) {
  return new EscposBuilder(opts)
}

/**
 * 模拟打印机：把要打印的内容落成 txt 文件，不经过任何真实设备。
 *
 * 用途：没有打印机、或不想每次接真机时，仍能验证
 *   · 小票/厨房单的**内容**对不对（菜品、数量、金额、桌号、用词）
 *   · ESC/POS 字节流是否生成、编码是否为 GB18030、切纸/加粗指令有没有发
 *
 * 输出位置优先级：config.printer.simulateDir > 当前用户桌面 > 用户主目录。
 * 每次打印写两个文件：
 *   .txt  人类可读内容（先看这个）
 *   .bin  ESC/POS 原始字节（供进阶排查：验证指令与编码）
 */

import fs from 'node:fs'
import path from 'node:path'
import os from 'node:os'
import { formatDateTime } from '../util/time.js'
import { printError } from '../util/errors.js'

/** 取当前用户桌面；拿不到就退回主目录（打包后 process.env 可能不完整） */
export function desktopDir() {
  const home = os.homedir()
  const candidates = [
    process.env.YUPOS_SIM_DIR,
    process.env.USERPROFILE && path.join(process.env.USERPROFILE, 'Desktop'),
    path.join(home, 'Desktop'),
    home
  ].filter(Boolean)
  for (const dir of candidates) {
    try {
      if (fs.existsSync(dir) && fs.statSync(dir).isDirectory()) return dir
    } catch {
      /* 忽略不可访问的候选 */
    }
  }
  return home
}

/**
 * 解析模拟输出目录。
 * 显式配置了 simulateDir 就直接用它（不再套子目录），
 * 只有走默认桌面时才放进 `yupos-模拟打印` 子文件夹，避免糊一桌面。
 * @param {{ simulateDir?: string }} opts
 */
export function resolveSimulateDir({ simulateDir } = {}) {
  const dir = simulateDir ? path.resolve(simulateDir) : path.join(desktopDir(), 'yupos-模拟打印')
  fs.mkdirSync(dir, { recursive: true })
  return dir
}

/** 文件名里的非法字符要清掉，否则 Windows 建不了文件 */
function safeName(s) {
  return String(s || '')
    .replace(/[\\/:*?"<>|]/g, '_')
    .replace(/\s+/g, ' ')
    .trim()
    .slice(0, 40)
}

function stamp(d = new Date()) {
  const p = (n) => String(n).padStart(2, '0')
  return (
    `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-` +
    `${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`
  )
}

/**
 * 把 ESC/POS 字节翻译成人能看的指令清单。
 * 只翻译本系统实际用到的指令，遇到不认识的按十六进制列出，便于发现指令发错。
 */
export function describeEscpos(buf) {
  const ESC = 0x1b
  const GS = 0x1d
  const FS = 0x1c
  const out = []
  let i = 0
  let text = ''

  const flushText = () => {
    if (!text) return
    out.push(`  [文本] ${text}`)
    text = ''
  }

  // 数字按 GB18030 解码（中文热敏打印机的实际编码）
  const decoder = new TextDecoder('gb18030')

  while (i < buf.length) {
    const b = buf[i]
    if (b === ESC) {
      flushText()
      const n = buf[i + 1]
      if (n === 0x40) {
        out.push('  [指令] 初始化打印机 ESC @')
        i += 2
      } else if (n === 0x61) {
        const a = ['左', '中', '右'][buf[i + 2]] || buf[i + 2]
        out.push(`  [指令] 对齐 ${a}  ESC a ${buf[i + 2]}`)
        i += 3
      } else if (n === 0x45) {
        out.push(`  [指令] ${buf[i + 2] ? '加粗开' : '加粗关'}  ESC E ${buf[i + 2]}`)
        i += 3
      } else if (n === 0x70) {
        out.push(`  [指令] 弹钱箱  ESC p ${buf[i + 2]} ${buf[i + 3]} ${buf[i + 4]}`)
        i += 5
      } else {
        out.push(`  [指令] 未知 ESC ${[n, buf[i + 2]].filter((x) => x !== undefined).map((x) => x.toString(16)).join(' ')}`)
        i += 3
      }
      continue
    }
    if (b === GS) {
      flushText()
      const n = buf[i + 1]
      if (n === 0x21) {
        out.push(`  [指令] 字号 ${buf[i + 2] === 0 ? '正常' : `0x${buf[i + 2].toString(16)}`}  GS ! ${buf[i + 2]}`)
        i += 3
      } else if (n === 0x56) {
        out.push(`  [指令] 切纸 ${buf[i + 2] === 0x41 ? '全切' : '半切'}  GS V`)
        i += 4
      } else if (n === 0x6b) {
        out.push(`  [指令] 条码 Code128（数据长度 ${buf[i + 3]}）`)
        i += 4 + (buf[i + 3] || 0)
      } else if (n === 0x68 || n === 0x77 || n === 0x48) {
        out.push(`  [指令] 条码设置 GS ${n.toString(16)} ${buf[i + 2]}`)
        i += 3
      } else {
        out.push(`  [指令] 未知 GS ${[n, buf[i + 2]].filter((x) => x !== undefined).map((x) => x.toString(16)).join(' ')}`)
        i += 3
      }
      continue
    }
    if (b === FS) {
      flushText()
      out.push(`  [指令] 汉字模式 FS ${buf[i + 1].toString(16)}`)
      i += 2
      continue
    }
    if (b === 0x0a) {
      flushText()
      out.push('  [换行]')
      i += 1
      continue
    }
    // 普通字节：累积后按 GB18030 解码
    let j = i
    while (j < buf.length && buf[j] !== ESC && buf[j] !== GS && buf[j] !== FS && buf[j] !== 0x0a) j++
    text += decoder.decode(buf.subarray(i, j))
    i = j
  }
  flushText()

  // 连续换行折叠成一条，避免清单太长
  const merged = []
  let nl = 0
  for (const line of out) {
    if (line === '  [换行]') {
      nl++
      continue
    }
    if (nl) {
      merged.push(`  [换行 ×${nl}]`)
      nl = 0
    }
    merged.push(line)
  }
  if (nl) merged.push(`  [换行 ×${nl}]`)
  return merged
}

/**
 * 写出模拟打印文件
 * @param {{ kind:string, label?:string, printerName?:string, content:string, buffer?:Buffer, simulateDir?:string, paperCols?:number }} opts
 * @returns {{ dir:string, txtPath:string, binPath:string|null, bytes:number }}
 */
export function writeSimulatedPrint(opts = {}) {
  const { kind = 'print', label = '', printerName = '(未配置)', content = '', buffer, paperCols } = opts
  const dir = resolveSimulateDir({ simulateDir: opts.simulateDir, kind })
  const base = `${stamp()}-${kind}${label ? `-${safeName(label)}` : ''}`

  try {
    const header = [
      '════════════════ yupos 模拟打印 ════════════════',
      `打印时间 : ${formatDateTime()}`,
      `单据类型 : ${kind}${label ? ` / ${label}` : ''}`,
      `目标打印机: ${printerName}${printerName === '(未配置)' ? '（未配置真实打印机，仅模拟）' : ''}`,
      `纸张列数 : ${paperCols || '-'}`,
      `字节数   : ${buffer?.length ?? '-'}`,
      '────────────────────────────────────────────────',
      '以下为实际要送到打印机的内容（' + (buffer ? '按 GB18030 解码' : '文本') + '）：',
      ''
    ].join('\n')

    const body = `${header}${content}\n`

    const tail = buffer?.length
      ? [
          '',
          '────────────────────────────────────────────────',
          `ESC/POS 指令清单（原始 ${buffer.length} 字节）：`,
          ...describeEscpos(buffer),
          '',
          `另外已写出原始字节文件：${base}.bin`,
          '若中文乱码，请检查打印机编码设置（本系统默认 GB18030）。'
        ].join('\n')
      : ''

    const txtPath = path.join(dir, `${base}.txt`)
    fs.writeFileSync(txtPath, body + tail, 'utf8')

    let binPath = null
    if (buffer?.length) {
      binPath = path.join(dir, `${base}.bin`)
      fs.writeFileSync(binPath, buffer)
    }

    return { dir, txtPath, binPath, bytes: buffer?.length || Buffer.byteLength(content) }
  } catch (err) {
    throw printError('写出模拟打印文件失败', err?.message)
  }
}

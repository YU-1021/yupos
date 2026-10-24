/**
 * 现场运维支持：一键导出诊断信息 / 一键备份数据库。
 *
 * 为什么需要：
 *   · 收银机在店里，出问题时电话里说不清 —— 导出诊断包发过来就行
 *   · SQLite 开了 WAL，数据分散在 .db / -wal / -shm 三个文件里，
 *     只拷 .db 会丢最近的订单 —— 备份必须三件套一起
 */

import fs from 'node:fs'
import path from 'node:path'
import os from 'node:os'
import { formatDateTime } from './util/time.js'

function stamp(d = new Date()) {
  const p = (n) => String(n).padStart(2, '0')
  return (
    `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-` +
    `${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`
  )
}

/** 桌面优先，拿不到就退回用户主目录 */
export function outputDir(preferred) {
  const home = os.homedir()
  const candidates = [preferred, path.join(home, 'Desktop'), home].filter(Boolean)
  for (const dir of candidates) {
    try {
      if (fs.existsSync(dir) && fs.statSync(dir).isDirectory()) return dir
    } catch {
      /* 忽略 */
    }
  }
  return home
}

const sizeOf = (p) => {
  try {
    return fs.existsSync(p) ? fs.statSync(p).size : 0
  } catch {
    return 0
  }
}

/**
 * 导出诊断信息到单个文本文件（比 zip 更省事：用户直接微信发过来即可）
 * @param {{ userDataDir:string, dbFile:string, health:object, appInfo:object, outDir?:string, logger?:object }} opts
 */
export function exportDiagnostics(opts = {}) {
  const { userDataDir, dbFile, health, appInfo, outDir, logger } = opts
  const dir = outputDir(outDir)
  const file = path.join(dir, `yupos-诊断信息-${stamp()}.txt`)

  const stat = (p) => (fs.existsSync(p) ? `${(fs.statSync(p).size / 1024).toFixed(1)} KB` : '不存在')
  const lines = []

  lines.push('════════════ yupos 诊断信息 ════════════')
  lines.push(`导出时间 : ${formatDateTime()}`)
  lines.push(`门店名称 : ${appInfo?.shopName || '-'}    机器号: ${appInfo?.machineNo || '-'}`)
  lines.push(`应用版本 : ${appInfo?.version || '-'}    运行模式: ${appInfo?.dev ? '开发' : '生产'}`)
  lines.push('')
  lines.push('── 运行环境 ──')
  lines.push(`平台     : ${appInfo?.platform?.platform}-${appInfo?.platform?.arch}  ${appInfo?.platform?.release || ''}`)
  lines.push(`Electron : ${appInfo?.platform?.electron || '-'}    Node: ${appInfo?.platform?.node || '-'}`)
  lines.push(`主机名   : ${appInfo?.platform?.hostname || '-'}`)
  lines.push(`本机 IP  : ${appInfo?.net?.localIPv4 || '-'}`)
  lines.push('')
  lines.push('── 数据文件 ──')
  lines.push(`数据目录 : ${userDataDir}`)
  lines.push(`主库     : ${stat(dbFile)}    WAL: ${stat(`${dbFile}-wal`)}    SHM: ${stat(`${dbFile}-shm`)}`)
  lines.push('（备份时这三个文件必须一起拷，否则会丢最近数据）')
  lines.push('')
  lines.push('── 数据库 ──')
  lines.push(`驱动     : ${health?.database?.driver || '-'}   SQLite: ${health?.database?.version || '-'}`)
  lines.push(`日志模式 : ${health?.database?.journal || '-'}    外键: ${health?.database?.foreignKeys ? '开' : '关'}`)
  lines.push(`结构版本 : v${health?.migrations?.current ?? '-'}`)
  lines.push(`表数量   : ${(health?.database?.tables || []).length}`)
  lines.push('')
  lines.push('── 业务数据量 ──')
  for (const [k, v] of Object.entries(health?.data || {})) lines.push(`  ${k.padEnd(14)} ${v}`)
  lines.push('')
  lines.push('── 运行状态 ──')
  const rt = health?.runtime || {}
  lines.push(`磁盘剩余 : ${rt.diskFreeMB ?? '-'} MB`)
  lines.push(`打印机   : 已配置 ${rt.printersConfigured ?? 0} 台${rt.printSimulate ? '（打印模拟模式已开启，不送真机）' : ''}`)
  lines.push(`打印输出 : ${rt.printTargetDir || '-'}`)
  lines.push(`支付     : ${rt.payMock ? '模拟模式（不产生真实扣款）' : rt.payReady ? '真实商户已配置' : '未配置'}`)
  lines.push(`最近打印 : ${rt.lastPrintAt || '无记录'}`)
  lines.push(`最近收款 : ${rt.lastPayAt || '无记录'}`)
  lines.push('')
  lines.push('── 问题清单 ──')
  const problems = health?.problems || []
  lines.push(problems.length ? problems.map((p) => `  ⚠ ${p}`).join('\n') : '  未发现阻塞性问题')
  lines.push('')
  lines.push('── 最近日志（最多 200 行）──')

  // 附最近日志，现场排障基本靠它
  try {
    const logsDir = path.join(userDataDir, 'logs')
    if (fs.existsSync(logsDir)) {
      const files = fs
        .readdirSync(logsDir)
        .filter((f) => f.endsWith('.log'))
        .sort()
        .reverse()
      if (files.length) {
        lines.push(`日志文件 : ${files[0]}`)
        const content = fs.readFileSync(path.join(logsDir, files[0]), 'utf8').split(/\r?\n/)
        lines.push(...content.slice(-200))
      } else {
        lines.push('（暂无日志文件）')
      }
    } else {
      lines.push('（日志目录不存在）')
    }
  } catch (err) {
    lines.push(`（读取日志失败：${err?.message}）`)
  }

  try {
    fs.writeFileSync(file, lines.join('\n'), 'utf8')
  } catch (err) {
    logger?.error('诊断信息写出失败:', err?.message)
    throw err
  }
  logger?.info(`诊断信息已导出：${file}`)
  return { file, dir, bytes: sizeOf(file) }
}

/**
 * 备份数据库（.db/-wal/-shm 三件套一起拷）。
 * 采用 SQLite 官方的 `VACUUM INTO` 更稳妥，但需要数据库连接；
 * 这里做的是**文件级冷备**（要求先退出程序或至少确认 WAL 已合并），
 * 因此界面上会明确提示"建议先退出程序"。
 * @param {{ userDataDir:string, dbFile:string, outDir?:string, logger?:object }} opts
 */
export function backupDatabase(opts = {}) {
  const { dbFile, outDir, logger } = opts
  const dir = outputDir(outDir)
  const folder = path.join(dir, `yupos-数据备份-${stamp()}`)
  fs.mkdirSync(folder, { recursive: true })

  const copied = []
  for (const suffix of ['', '-wal', '-shm']) {
    const src = `${dbFile}${suffix}`
    if (!fs.existsSync(src)) continue
    const dest = path.join(folder, path.basename(src))
    fs.copyFileSync(src, dest)
    copied.push({ name: path.basename(src), bytes: sizeOf(dest) })
  }
  if (!copied.length) throw new Error('数据库文件不存在，无法备份')

  fs.writeFileSync(
    path.join(folder, '备份说明.txt'),
    [
      'yupos 数据备份',
      `备份时间 : ${formatDateTime()}`,
      `来源     : ${dbFile}`,
      '',
      '文件说明：',
      '  yupos.db       主库',
      '  yupos.db-wal   WAL 日志（**含最近未合并的数据，必须一起保留**）',
      '  yupos.db-shm   共享内存索引（可缺，恢复时程序会重建）',
      '',
      '恢复方法：',
      '  1) 退出收银程序',
      '  2) 把这几个文件拷回原数据目录，覆盖同名文件',
      '  3) 重新启动程序',
      '',
      `本目录共 ${copied.length} 个文件，合计 ${(copied.reduce((s, f) => s + f.bytes, 0) / 1024).toFixed(1)} KB`
    ].join('\n'),
    'utf8'
  )

  logger?.info(`数据库已备份：${folder}（${copied.length} 个文件）`)
  return {
    folder,
    dir,
    files: copied,
    totalBytes: copied.reduce((s, f) => s + f.bytes, 0),
    /** 提示界面：备份期间若程序在写库，可能捕获到不一致快照 */
    warning: '文件级备份，建议在停止营业或退出程序后执行'
  }
}

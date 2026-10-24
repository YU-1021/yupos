/**
 * 启动兜底（生产可用性的最后一道防线）。
 *
 * 背景：打包后由桌面图标启动，**没有控制台**。若初始化抛异常，
 * 用户看到的是"程序一闪就没了"，无从下手。
 * 因此这里做两件事：
 *   1. 把失败详情写进统一输出目录下的 `启动失败-*.log`
 *      （默认 <桌面>/yupos-诊断，不受日志组件初始化失败影响）
 *   2. 弹一个系统对话框，明确告诉用户日志在哪里、该怎么办
 *
 * 注意：本模块不能依赖 logger / 数据库——它们可能正是失败原因；
 * 目录解析走 output-paths（它同样不依赖这些）。
 */

import fs from 'node:fs'
import path from 'node:path'
import { resolveOutputDir } from './output-paths.js'

/**
 * 把启动失败落盘
 * @param {string} userDataDir 仅用于写入到诊断文件里的"数据目录"信息
 * @param {Error|string} err
 * @param {{ outputDir?: string }} [opts]
 * @returns {string|null} 写出的文件路径
 */
export function writeBootFailure(userDataDir, err, opts = {}) {
  try {
    const dir = resolveOutputDir({ outputDir: opts.outputDir, ensure: true })
    const now = new Date()
    const p = (n) => String(n).padStart(2, '0')
    const stamp =
      `${now.getFullYear()}${p(now.getMonth() + 1)}${p(now.getDate())}-` +
      `${p(now.getHours())}${p(now.getMinutes())}${p(now.getSeconds())}`
    const file = path.join(dir, `启动失败-${stamp}.log`)
    const detail = err instanceof Error ? err.stack || err.message : String(err)
    fs.writeFileSync(
      file,
      [
        `启动失败时间: ${now.toLocaleString('zh-CN')}`,
        `应用版本   : ${process.versions.electron ? 'electron ' + process.versions.electron : '-'}`,
        `Node 版本  : ${process.versions.node}`,
        `数据目录   : ${userDataDir}`,
        '',
        '错误详情：',
        detail,
        ''
      ].join('\n'),
      'utf8'
    )
    return file
  } catch {
    return null
  }
}

/**
 * 启动失败时提示用户（对话框不可用则忽略，不能因提示失败再抛一次）
 * @param {{ dialog: object, userDataDir: string, err: Error|string, silent?: boolean, outputDir?: string }} opts
 */
export function reportBootFailure({ dialog, userDataDir, err, silent = false, outputDir }) {
  const file = writeBootFailure(userDataDir, err, { outputDir })
  const message = err instanceof Error ? err.message : String(err)
  const tail = file
    ? `\n\n日志文件：\n${file}\n\n请把该文件发给技术支持；也可先尝试重启程序。`
    : '\n\n未能写出日志文件，请检查输出目录是否可写。'
  console.error('[fatal] 启动失败:', err)
  if (silent) return file
  try {
    dialog?.showErrorBox?.('收银系统启动失败', `${message}${tail}`)
  } catch {
    /* 提示失败不影响退出流程 */
  }
  return file
}

/**
 * 启动前自检：数据目录可写、磁盘剩余空间（SQLite 需要写 WAL）。
 * @param {{ userDataDir: string, logger?: object, minFreeMB?: number }} opts
 * @returns {{ ok:boolean, problems:string[], freeMB:number|null }}
 */
export function preflight({ userDataDir, logger, minFreeMB = 50 } = {}) {
  const problems = []
  let freeMB = null

  // 数据目录可写（SQLite 要写 -wal/-shm 与 DB 文件）
  try {
    fs.mkdirSync(userDataDir, { recursive: true })
    const probe = path.join(userDataDir, `.write-probe-${Date.now()}`)
    fs.writeFileSync(probe, 'ok')
    fs.unlinkSync(probe)
  } catch (err) {
    problems.push(`数据目录不可写：${userDataDir}（${err?.message}）`)
  }

  // 剩余空间：SQLite 写 WAL 需要空间，满了会直接写失败
  try {
    const stat = fs.statfsSync ? fs.statfsSync(userDataDir) : null
    if (stat) {
      freeMB = Math.floor((Number(stat.bsize) * Number(stat.bavail)) / 1024 / 1024)
      if (freeMB < minFreeMB) {
        problems.push(`磁盘剩余空间不足（${freeMB} MB），请清理后重启，否则订单可能写入失败`)
      }
    }
  } catch {
    /* statfs 不可用时跳过，不阻塞启动 */
  }

  if (problems.length) logger?.warn(`启动前自检发现问题：${problems.join('；')}`)
  return { ok: problems.length === 0, problems, freeMB }
}

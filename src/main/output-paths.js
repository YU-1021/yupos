/**
 * 统一输出目录解析：诊断信息、数据备份、模拟打印都往同一个地方放。
 *
 * 背景（现场反馈）：这些文件原先各自散落在**桌面根目录**上，
 * 很快就糊满一屏。现在统一收进一个目录：
 *
 *   默认 <桌面>/yupos-诊断
 *
 * 优先级：
 *   config.app.outputDir（系统设置里可改）
 *   > <桌面>/yupos-诊断
 *   > <用户主目录>/yupos-诊断（拿不到桌面时的兜底）
 *
 * 注意：本模块**不依赖 logger / 数据库**，因为它也被启动流程使用。
 */

import fs from 'node:fs'
import path from 'node:path'
import os from 'node:os'

/** 统一输出目录名（桌面下） */
export const OUTPUT_DIR_NAME = 'yupos-诊断'

/**
 * 取当前用户桌面；拿不到就退回主目录。
 * 允许 YUPOS_DESKTOP 覆盖（自检/测试用它避免污染真实桌面）。
 */
export function desktopDir() {
  const home = os.homedir()
  const candidates = [
    process.env.YUPOS_DESKTOP,
    process.env.USERPROFILE && path.join(process.env.USERPROFILE, 'Desktop'),
    process.env.USERPROFILE && path.join(process.env.USERPROFILE, '桌面'),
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
 * 解析统一输出目录（不创建）
 * @param {{ outputDir?: string, ensure?: boolean }} opts
 * @returns {string}
 */
export function resolveOutputDir({ outputDir, ensure = false } = {}) {
  const dir = outputDir ? path.resolve(outputDir) : path.join(desktopDir(), OUTPUT_DIR_NAME)
  if (ensure) {
    try {
      fs.mkdirSync(dir, { recursive: true })
    } catch {
      /* 创建失败时交给调用方处理写文件错误 */
    }
  }
  return dir
}

/** 兼容旧名：仅解析目录，不再附加子目录（子目录由调用方自己拼） */
export function outputBase(opts) {
  return resolveOutputDir(opts)
}

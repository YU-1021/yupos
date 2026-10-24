/**
 * 路径解析：兼容 electron-vite 开发态（out/main/…）与打包态（app.asar/out/main/…）。
 */

import path from 'node:path'
import fs from 'node:fs'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url)) // <root>/out/main （或 src/main 若被单独执行）

/** 项目/应用根目录 */
export const rootDir = path.resolve(here, '..', '..')

const candidates = {
  preload: [
    path.join(rootDir, 'out', 'preload', 'index.cjs'),
    path.join(rootDir, 'out', 'preload', 'index.js'),
    path.join(rootDir, 'out', 'preload', 'index.mjs'),
    path.join(rootDir, 'src', 'preload', 'index.js')
  ],
  rendererIndex: [
    path.join(rootDir, 'out', 'renderer', 'index.html'),
    path.join(rootDir, 'src', 'renderer', 'index.html')
  ],
  icon: [path.join(rootDir, 'resources', 'icon.ico'), path.join(rootDir, 'build', 'icon.ico')],
  configDir: [path.join(rootDir, 'config')],
  certDir: [path.join(rootDir, 'cert')]
}

function firstExisting(list) {
  return list.find((p) => fs.existsSync(p)) || null
}

export const paths = {
  rootDir,
  preload: () => firstExisting(candidates.preload),
  rendererIndex: () => firstExisting(candidates.rendererIndex),
  icon: () => firstExisting(candidates.icon),
  configDir: () => firstExisting(candidates.configDir),
  certDir: () => firstExisting(candidates.certDir)
}

export function describePaths() {
  return {
    rootDir,
    preload: paths.preload(),
    rendererIndex: paths.rendererIndex(),
    configDir: paths.configDir()
  }
}

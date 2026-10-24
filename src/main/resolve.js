/**
 * 路径解析：兼容三种形态
 *   1. 开发态（electron-vite）   → <root>/src/*、<root>/out/*、<root>/config
 *   2. 打包态（asar 内代码）     → <install>/resources/app.asar/out/*（preload/renderer 在包内）
 *   3. 打包态（asar 外部资源）   → <install>/resources/{config,cert,icon.ico}（extraResources）
 *
 * 注意事项：process.resourcesPath 只在 Electron 运行时存在；
 * 纯 Node（如冒烟测试）下必须降级为项目根目录，否则会抛异常。
 */

import path from 'node:path'
import fs from 'node:fs'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url)) // <root>/out/main（打包后为 app.asar/out/main）
const bundledRoot = path.resolve(here, '..', '..') // 打包后即 app.asar 根

/** 打包态的外部资源根目录（<install>/resources）；非 Electron 环境为空 */
const resourcesPath =
  typeof process.resourcesPath === 'string' && process.resourcesPath ? process.resourcesPath : null

export const isPackaged = !!resourcesPath

const candidates = {
  preload: [
    path.join(bundledRoot, 'out', 'preload', 'index.cjs'),
    path.join(bundledRoot, 'out', 'preload', 'index.js'),
    path.join(bundledRoot, 'out', 'preload', 'index.mjs'),
    path.join(bundledRoot, 'src', 'preload', 'index.js')
  ],
  rendererIndex: [
    path.join(bundledRoot, 'out', 'renderer', 'index.html'),
    path.join(bundledRoot, 'src', 'renderer', 'index.html')
  ],
  // extraResources：打包后位于 <install>/resources/ 下，asar 内不存在
  icon: [
    ...(resourcesPath ? [path.join(resourcesPath, 'icon.ico')] : []),
    path.join(bundledRoot, 'resources', 'icon.ico'),
    path.join(bundledRoot, 'build', 'icon.ico')
  ],
  configDir: [
    ...(resourcesPath ? [path.join(resourcesPath, 'config')] : []),
    path.join(bundledRoot, 'config')
  ],
  certDir: [
    ...(resourcesPath ? [path.join(resourcesPath, 'cert')] : []),
    path.join(bundledRoot, 'cert')
  ]
}

function firstExisting(list) {
  return list.find((p) => {
    try {
      return fs.existsSync(p)
    } catch {
      return false
    }
  }) || null
}

export const rootDir = bundledRoot

export const paths = {
  rootDir,
  resourcesPath,
  preload: () => firstExisting(candidates.preload),
  rendererIndex: () => firstExisting(candidates.rendererIndex),
  icon: () => firstExisting(candidates.icon),
  configDir: () => firstExisting(candidates.configDir),
  certDir: () => firstExisting(candidates.certDir),
  /** 全部候选路径，便于排障时打印 */
  candidates
}

export function describePaths() {
  return {
    packaged: isPackaged,
    rootDir,
    resourcesPath,
    preload: paths.preload(),
    rendererIndex: paths.rendererIndex(),
    configDir: paths.configDir(),
    certDir: paths.certDir(),
    icon: paths.icon()
  }
}

/**
 * 冒烟测试启动器：注册 @shared 解析钩子后再加载测试脚本。
 * 用法：node scripts/run-smoke.mjs
 */

import { register } from 'node:module'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
register('./alias-loader.mjs', pathToFileURL(here + path.sep).href)

await import(pathToFileURL(path.join(here, 'smoke.mjs')).href)

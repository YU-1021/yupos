/**
 * 模拟打印演示启动器：先注册 @shared 解析钩子，再执行演示脚本。
 * 用法：npm run print:demo
 */

import { register } from 'node:module'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
register('./alias-loader.mjs', pathToFileURL(here + path.sep).href)

await import(pathToFileURL(path.join(here, 'print-demo.mjs')).href)

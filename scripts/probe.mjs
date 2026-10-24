/**
 * 把探针脚本复制到 out/ 后交给 electron 执行。
 * 之所以要复制：electron 以 out/main/index.js 所在项目为根启动，
 * 直接跑 scripts/probe.cjs 会让 require('electron') 解析失败。
 */

import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const src = path.join(root, 'scripts', 'probe.cjs')
const destDir = path.join(root, 'out')
const dest = path.join(destDir, 'probe.cjs')

fs.mkdirSync(destDir, { recursive: true })
fs.copyFileSync(src, dest)

const electronBin = path.join(root, 'node_modules', 'electron', 'cli.js')
if (!fs.existsSync(electronBin)) {
  console.error('未找到 electron，请先执行 npm install')
  process.exit(1)
}

const child = spawn(process.execPath, [electronBin, dest], {
  cwd: root,
  stdio: 'inherit'
})

child.on('exit', (code) => {
  const reportFile = path.join(root, 'probe-report.json')
  if (fs.existsSync(reportFile)) {
    console.log('\n=== 探针结果 ===')
    console.log(fs.readFileSync(reportFile, 'utf8'))
  }
  process.exit(code ?? 0)
})

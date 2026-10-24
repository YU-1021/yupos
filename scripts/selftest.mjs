/**
 * 在真实 Electron 进程中运行端到端自检。
 *
 * 特点：使用独立数据目录（.selftest/），不污染现场数据库；
 * 走真实 IPC 通道处理器，验证 main → IPC → 仓储 → SQLite → 支付编排 全链路。
 *
 * 用法：npm run selftest
 */

import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const userData = path.join(root, '.selftest')

if (!fs.existsSync(path.join(root, 'out', 'main', 'index.js'))) {
  console.error('未找到构建产物，请先执行 npm run build')
  process.exit(1)
}

// 每次自检使用干净数据目录，保证结果可复现
fs.rmSync(userData, { recursive: true, force: true })
fs.mkdirSync(userData, { recursive: true })

const electronBin = path.join(root, 'node_modules', 'electron', 'cli.js')
if (!fs.existsSync(electronBin)) {
  console.error('未找到 electron，请先执行 npm install')
  process.exit(1)
}

const env = { ...process.env, YUPOS_SELFTEST: '1', YUPOS_USER_DATA: userData }
delete env.ELECTRON_RUN_AS_NODE

const child = spawn(process.execPath, [electronBin, '.'], {
  cwd: root,
  env,
  stdio: 'inherit'
})

child.on('exit', (code) => {
  const reportFile = path.join(userData, 'selftest-report.json')
  if (fs.existsSync(reportFile)) {
    const report = JSON.parse(fs.readFileSync(reportFile, 'utf8'))
    console.log(`\n自检报告：${reportFile}`)
    console.log(`Electron ${report.electron} / Node ${report.node} / 通道 ${report.channels} 个`)
    console.log(`结果：通过 ${report.passed} 项，失败 ${report.failed} 项`)
  } else {
    console.error('未生成自检报告，请检查上方输出')
  }
  process.exit(code ?? 1)
})

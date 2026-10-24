/**
 * 在真实 Electron 进程中运行端到端自检。
 *
 * 特点：使用独立数据目录（.selftest/），不污染现场数据库；
 * 走真实 IPC 通道处理器，验证 main → IPC → 仓储 → SQLite → 支付编排 全链路。
 *
 * 用法：
 *   npm run selftest              开发态（用 node_modules 里的 electron 跑 out/）
 *   npm run selftest -- --packaged 验证真实打包产物（release/win-unpacked 下的 exe）
 *
 * --packaged 会顺带验证 asar 内的路径解析是否正确，这是交付前最容易踩坑的地方。
 */

import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const packaged = process.argv.includes('--packaged')
const userData = path.join(root, packaged ? '.selftest-packaged' : '.selftest')

const { productName } = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8'))
const APP_NAME = productName || '大排档收银'

/**
 * 定位打包后的 exe。
 * electron-builder 的输出目录含版本号（release/<version>/win-unpacked/），
 * 因此按版本目录倒序扫描，取最新一次打包结果。
 */
function findPackagedExe() {
  const releaseRoot = path.join(root, 'release')
  if (!fs.existsSync(releaseRoot)) return null
  const names = [`${APP_NAME}.exe`, 'yupos.exe']
  const dirs = fs
    .readdirSync(releaseRoot, { withFileTypes: true })
    .filter((d) => d.isDirectory())
    .map((d) => path.join(releaseRoot, d.name))
    .sort()
    .reverse()
  for (const dir of dirs) {
    for (const unpacked of [path.join(dir, 'win-unpacked'), dir]) {
      for (const name of names) {
        const candidate = path.join(unpacked, name)
        if (fs.existsSync(candidate)) return candidate
      }
    }
  }
  return null
}

/** 解析待运行的可执行文件：打包态用 exe，开发态用 electron + 项目目录 */
function resolveTarget() {
  if (!packaged) {
    if (!fs.existsSync(path.join(root, 'out', 'main', 'index.js'))) {
      console.error('未找到构建产物，请先执行 npm run build')
      process.exit(1)
    }
    const cli = path.join(root, 'node_modules', 'electron', 'cli.js')
    if (!fs.existsSync(cli)) {
      console.error('未找到 electron，请先执行 npm install')
      process.exit(1)
    }
    return { exe: process.execPath, args: [cli, '.'], label: '开发态（out/）' }
  }

  const exe = findPackagedExe()
  if (!exe) {
    console.error('未找到打包产物，请先执行 npm run pack:dir 或 npm run pack:win')
    process.exit(1)
  }
  return { exe, args: [], label: `打包态（${path.relative(root, exe)}）` }
}

const target = resolveTarget()

// 每次自检使用干净数据目录，保证结果可复现
fs.rmSync(userData, { recursive: true, force: true })
fs.mkdirSync(userData, { recursive: true })

const env = { ...process.env, YUPOS_SELFTEST: '1', YUPOS_USER_DATA: userData }
delete env.ELECTRON_RUN_AS_NODE
delete env.ELECTRON_RENDERER_URL
// 自检绝不碰真实桌面：把输出目录重定向到自检目录内
const fakeDesktop = path.join(userData, 'desktop')
fs.mkdirSync(fakeDesktop, { recursive: true })
env.YUPOS_DESKTOP = fakeDesktop

console.log(`运行目标：${target.label}`)
console.log(`数据目录：${userData}\n`)

const child = spawn(target.exe, target.args, { cwd: root, env, stdio: 'inherit' })

child.on('exit', (code) => {
  const reportFile = path.join(userData, 'selftest-report.json')
  if (!fs.existsSync(reportFile)) {
    console.error('未生成自检报告，请检查上方输出')
    process.exit(1)
  }
  const report = JSON.parse(fs.readFileSync(reportFile, 'utf8'))
  console.log(`\n自检报告：${reportFile}`)
  console.log(`Electron ${report.electron} / Node ${report.node} / 通道 ${report.channels} 个`)
  console.log(`结果：通过 ${report.passed} 项，失败 ${report.failed} 项`)
  const fails = report.results.filter((r) => !r.ok)
  for (const f of fails) console.log(`  FAIL ${f.name}  ${f.extra}`)
  process.exit(code ?? (report.failed ? 1 : 0))
})

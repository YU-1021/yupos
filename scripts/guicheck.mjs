/**
 * 界面自检启动器：以真实窗口启动应用，检查渲染结果后自动退出。
 * 用法：npm run guicheck
 */

import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const userData = path.join(root, '.guitest')

if (!fs.existsSync(path.join(root, 'out', 'renderer', 'index.html'))) {
  console.error('未找到渲染产物，请先执行 npm run build')
  process.exit(1)
}

fs.rmSync(userData, { recursive: true, force: true })
fs.mkdirSync(userData, { recursive: true })

const electronBin = path.join(root, 'node_modules', 'electron', 'cli.js')
const env = {
  ...process.env,
  YUPOS_GUI_CHECK: '1',
  YUPOS_USER_DATA: userData,
  // 强制走打包产物（file://加载 out/renderer），验证真实交付形态
  NODE_ENV: 'production'
}
delete env.ELECTRON_RUN_AS_NODE
delete env.ELECTRON_RENDERER_URL

const child = spawn(process.execPath, [electronBin, '.'], { cwd: root, env, stdio: 'inherit' })

child.on('exit', (code) => {
  const reportFile = path.join(userData, 'gui-check-report.json')
  if (!fs.existsSync(reportFile)) {
    console.error('未生成界面自检报告')
    process.exit(1)
  }
  const report = JSON.parse(fs.readFileSync(reportFile, 'utf8'))
  console.log(`\n界面自检：${reportFile}`)
  console.log(`  页面加载      : ${report.loaded}`)
  console.log(`  预加载桥      : ${report.probe?.hasBridge} (${(report.probe?.bridgeKeys || []).join(', ')})`)
  console.log(`  Vue 已挂载    : ${report.probe?.mounted} (#app 子节点 ${report.probe?.childCount})`)
  console.log(`  侧边导航项    : ${report.probe?.sidebarItems}`)
  console.log(`  处于登录门    : ${report.probe?.isLoginGate}`)
  console.log(`  渲染错误      : ${report.errors.length}`)
  console.log(`  控制台错误    : ${report.consoleErrors.length}`)
  if (report.consoleErrors?.length) {
    for (const e of report.consoleErrors) console.log(`    - ${e}`)
  }
  if (report.errors?.length) {
    for (const e of report.errors) console.log(`    - ${e}`)
  }
  console.log(`  首屏文案      : ${report.probe?.textSample}`)
  process.exit(code ?? 1)
})

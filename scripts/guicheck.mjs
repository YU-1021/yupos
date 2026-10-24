/**
 * 界面自检：以真实窗口启动应用，检查渲染结果后自动退出。
 *
 * 用法：
 *   npm run guicheck               开发态（加载构建产物 out/renderer）
 *   npm run guicheck -- --packaged 验证真实打包产物（asar 形态）
 */

import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const packaged = process.argv.includes('--packaged')
const userData = path.join(root, packaged ? '.guitest-packaged' : '.guitest')

const { productName } = JSON.parse(fs.readFileSync(path.join(root, 'package.json'), 'utf8'))
const APP_NAME = productName || '大排档收银'

/** 定位打包后的 exe：输出目录含版本号，按版本目录倒序取最新 */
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

function resolveTarget() {
  if (!packaged) {
    if (!fs.existsSync(path.join(root, 'out', 'renderer', 'index.html'))) {
      console.error('未找到渲染产物，请先执行 npm run build')
      process.exit(1)
    }
    const cli = path.join(root, 'node_modules', 'electron', 'cli.js')
    return { exe: process.execPath, args: [cli, '.'], label: '开发态（out/renderer）' }
  }

  const exe = findPackagedExe()
  if (!exe) {
    console.error('未找到打包产物，请先执行 npm run pack:win')
    process.exit(1)
  }
  return { exe, args: [], label: `打包态（${path.relative(root, exe)}）` }
}

const target = resolveTarget()

fs.rmSync(userData, { recursive: true, force: true })
fs.mkdirSync(userData, { recursive: true })

const env = {
  ...process.env,
  YUPOS_GUI_CHECK: '1',
  YUPOS_USER_DATA: userData,
  // 强制走 file:// 加载打包产物，验证真实交付形态
  NODE_ENV: 'production'
}
delete env.ELECTRON_RUN_AS_NODE
delete env.ELECTRON_RENDERER_URL
// 界面自检也不碰真实桌面：输出重定向到自检目录内
const fakeDesktop = path.join(userData, 'desktop')
fs.mkdirSync(fakeDesktop, { recursive: true })
env.YUPOS_DESKTOP = fakeDesktop

console.log(`运行目标：${target.label}`)
console.log(`数据目录：${userData}\n`)

const child = spawn(target.exe, target.args, { cwd: root, env, stdio: 'inherit' })

child.on('exit', (code) => {
  const reportFile = path.join(userData, 'gui-check-report.json')
  if (!fs.existsSync(reportFile)) {
    console.error('未生成界面自检报告')
    process.exit(1)
  }
  const report = JSON.parse(fs.readFileSync(reportFile, 'utf8'))
  console.log(`\n界面自检：${reportFile}`)
  console.log(`  页面加载      : ${report.loaded}`)
  console.log(`  自动登录      : ${JSON.stringify(report.loggedIn)}`)
  console.log(`  预加载桥      : ${report.probe?.hasBridge} (${(report.probe?.bridgeKeys || []).join(', ')})`)
  console.log(`  Vue 已挂载    : ${report.probe?.mounted} (#app 子节点 ${report.probe?.childCount})`)
  console.log(`  侧边导航项    : ${report.probe?.navItems}`)
  console.log('  逐页渲染：')
  for (const p of report.pages || []) {
    console.log(
      `    ${p.ok ? 'PASS' : 'FAIL'}  ${String(p.name).padEnd(6)} ${String(p.title || '').padEnd(22)} 文案 ${String(p.textLength).padStart(4)} 字` +
        (p.ok ? '' : `  ← ${p.failReason}  ${p.textSample}`)
    )
  }
  const orderPage = (report.pages || []).find((p) => p.name === '点单')
  if (orderPage?.marks) {
    console.log(
      `  点单页元素    : 选菜区=${orderPage.marks.menuBrowser} 明细清单=${orderPage.marks.cartPanel} 明细行=${orderPage.marks.cartRows} 桌号按钮=${orderPage.marks.tablePresets}`
    )
  }
  const detailPage = (report.pages || []).find((p) => p.name === '订单详情')
  if (detailPage) {
    console.log(
      `  详情页元素    : 明细行=${detailPage.marks.cartRows} 已退折叠=${detailPage.marks.voidedFold} 工单折叠=${detailPage.marks.ticketFold}`
    )
    console.log(`  详情页功能区  : ${(detailPage.features || []).join(' / ') || '（无）'}`)
    console.log(
      `  操作区按钮数  : ${detailPage.actionButtonCount ?? '-'}（收敛要求 ≤5）  旧版打印按钮: ${
        (detailPage.legacyButtons || []).length ? (detailPage.legacyButtons || []).join('/') : '已移除'
      }`
    )
  }
  const it = report.interactions || {}
  if (it.actions) {
    console.log(`  操作区按钮    : ${(it.actions.labels || []).join(' | ') || '（无）'}`)
    console.log(
      `  折叠菜单      : ${it.noMoreMenu ? '已移除 ✓' : '仍存在 ✗'}${
        it.actions.hasMoreButton ? '（还有「更多」按钮）' : ''
      }`
    )
  }
  if (it.dialog) {
    console.log(`  退菜弹窗      : ${it.dialog.dialogOpened ? '正常弹出' : '未弹出'}  标题=${it.dialog.dialogTitle || '-'}`)
  }
  console.log(`  prompt 可用性 : ${it.promptUsable}  ${it.verdict || ''}`)
  console.log('  布局体检（面板是否互相遮挡 / 内容是否被裁掉）：')
  for (const p of report.pages || []) {
    const L = p.layout || {}
    const S = L.scroller
    const bad = (L.maxOverlap || 0) > 1 || (L.clippedCount || 0) > 0
    const scrollText = S
      ? `滚动 ${S.sel} ${S.contentH}/${S.viewH}px · 滚到底可见 ${L.reachable ? '是' : '否'}`
      : `无需滚动(${L.pageViewH}px)`
    console.log(
      `    ${bad ? '✗' : '✓'}  ${String(p.name).padEnd(6)} 面板 ${String(L.panelCount).padStart(2)} 个 · ` +
        `最大重叠 ${String(L.maxOverlap ?? 0).padStart(3)}px · ${scrollText} · 被裁容器 ${L.clippedCount ?? 0}`
    )
  }
  console.log(`  渲染错误      : ${report.errors.length}`)
  console.log(`  控制台错误    : ${report.consoleErrors.length}`)
  for (const e of report.consoleErrors || []) console.log(`    - ${e}`)
  for (const e of report.errors || []) console.log(`    - ${e}`)
  process.exit(code ?? (report.ok ? 0 : 1))
})

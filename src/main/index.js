/**
 * 主进程入口。
 *
 * 职责边界（对齐项目约定）：
 *   主进程：数据库、打印、微信支付请求、配置、会话
 *   渲染进程：界面与交互
 *
 * 三种运行形态：
 *   1. 正常运行          → 开窗口 + 托盘，常驻使用
 *   2. YUPOS_SELFTEST=1  → 不开窗口，跑 IPC→仓储→SQLite→支付 全链路自检后退出
 *   3. YUPOS_GUI_CHECK=1 → 开窗口验证渲染结果（Vue 挂载 / 预加载桥 / 无渲染报错）后退出
 * 后两种均可用 YUPOS_USER_DATA 指向独立数据目录，避免污染现场数据。
 */

import { app, BrowserWindow, dialog } from 'electron'
import path from 'node:path'
import { createAppContext } from './app-context.js'
import { createMainWindow, createTray } from './windows.js'
import { createIpcRegistry } from './ipc/registry.js'
import { registerAllIpc } from './ipc/index.js'
import { describePaths, paths } from './resolve.js'
import { preflight, reportBootFailure } from './boot-guard.js'

const MODE =
  process.env.YUPOS_SELFTEST === '1' ? 'selftest' : process.env.YUPOS_GUI_CHECK === '1' ? 'guicheck' : 'normal'
const isDev = !app.isPackaged

// 必须在任何模块读取 app.getPath('userData') 之前完成覆盖，
// 否则自检会写到真实用户数据目录（Electron 会回落到 AppData\Roaming\yupos）。
if (MODE !== 'normal' && process.env.YUPOS_USER_DATA) {
  app.setPath('userData', path.resolve(process.env.YUPOS_USER_DATA))
}

let ctx = null
let tray = null
let quitting = false

/**
 * 控制流哨兵。
 *
 * 关键坑：Electron 会把 process.exit 改写成延迟退出
 *   process.exit = e => { process.exitCode = e; app.exit(process.exitCode || 0) }
 * 也就是说它**不会立即终止**当前调用栈，后面的代码照常执行。
 * 自检/界面检查必须先抛哨兵中断 bootstrap，否则会继续走到"创建窗口"，
 * 而此时数据库已在 teardown 中关闭，于是刷出误导性的
 * “数据库查询失败 / 启动失败”假报错。
 */
const EXIT_SENTINEL = Symbol('yupos.exit')

function exitNow(code) {
  quitting = true
  teardown()
  process.exit(code)
  throw EXIT_SENTINEL
}

// 收银机只能有一个实例：避免两个进程同时写 SQLite 造成单号/流水冲突。
// 自检/界面检查模式跳过单实例锁，便于与日常开发实例并存。
if (MODE === 'normal') {
  const gotLock = app.requestSingleInstanceLock()
  if (!gotLock) app.quit()
}

process.on('uncaughtException', (err) => {
  ctx?.logger?.error('主进程未捕获异常:', err?.stack || err?.message)
  if (!ctx) console.error('[fatal]', err)
})

process.on('unhandledRejection', (reason) => {
  ctx?.logger?.error('主进程未处理的 Promise 拒绝:', reason?.stack || String(reason))
  if (!ctx) console.error('[fatal]', reason)
})

app.on('second-instance', () => {
  const win = ctx?.mainWindow || BrowserWindow.getAllWindows()[0]
  if (win) {
    if (win.isMinimized()) win.restore()
    win.show()
    win.focus()
  }
})

/**
 * 退出清理：幂等，并摘掉会再次建窗口的监听器。
 *
 * 踩过的坑：在自检/界面检查里调用 process.exit() 会触发 Electron 的退出序列，
 * 期间 'activate' 会被再次触发去创建窗口，而此时数据库已关闭，
 * 于是刷出一堆"数据库查询失败"的假报错。因此退出前必须先摘掉这些监听。
 */
let tornDown = false
function teardown() {
  if (tornDown) return
  tornDown = true
  try {
    app.removeAllListeners('activate')
    app.removeAllListeners('window-all-closed')
    app.removeAllListeners('second-instance')
    tray?.destroy()
    tray = null
    ctx?.ipc?.dispose()
    ctx?.dispose()
  } catch (err) {
    console.error('[fatal] 退出清理失败:', err?.message)
  }
}

async function bootstrap() {
  // 启动前体检：数据目录可写、磁盘空间够用。
  // 打包后由桌面图标启动、没有控制台，这类问题必须在这里拦住并讲清楚。
  const guard = preflight({ userDataDir: app.getPath('userData') })
  if (!guard.ok) {
    const err = new Error(guard.problems.join('\n'))
    err.name = 'PreflightError'
    throw err
  }

  ctx = await createAppContext({ dev: isDev, configDir: paths.configDir() })
  ctx.logger.info(`启动模式=${MODE} | 路径解析: ${JSON.stringify(describePaths())}`)
  if (guard.freeMB !== null) ctx.logger.info(`磁盘剩余：${guard.freeMB} MB`)

  const ipc = createIpcRegistry(ctx)
  ctx.ipc = ipc
  registerAllIpc(ipc, ctx)
  if (tornDown) return // 极端情况下退出流程已开始

  // 只读自检：不开窗口
  if (MODE === 'selftest') {
    const { runSelfTest } = await import('./selftest.js')
    const report = await runSelfTest(ctx, { outDir: ctx.paths.userDataDir })
    ctx.logger.info(`自检结束，退出码=${report.failed ? 1 : 0}`)
    exitNow(report.failed ? 1 : 0)
  }

  const win = createMainWindow(ctx)
  ctx.setMainWindow(win)

  // 界面自检：加载后检查渲染结果并退出
  if (MODE === 'guicheck') {
    const { checkRenderer } = await import('./gui-check.js')
    const result = await checkRenderer(ctx, win)
    ctx.logger.info(`界面自检结束，ok=${result.ok}`)
    exitNow(result.ok ? 0 : 1)
  }

  tray = createTray(ctx, win, {
    onQuit: () => {
      quitting = true
      app.quit()
    }
  })

  ctx.logger.info(`资料自检: ${JSON.stringify(ctx.store.summary())}`)
  // 关键运行信息一次性写进日志，现场排障先看这一行
  ctx.logger.info(
    `运行环境：平台=${ctx.platform.platform}-${ctx.platform.arch} 主机=${ctx.platform.hostname} ` +
      `本机IP=${ctx.net.localIPv4} 打印模拟=${ctx.config.printer?.simulate ? '开' : '关'} ` +
      `支付模拟=${ctx.config.pay.wxpay.mock ? '开' : '关'}`
  )
}

app
  .whenReady()
  .then(bootstrap)
  .catch((err) => {
    if (err === EXIT_SENTINEL) return // 自检/界面检查的正常退出路径，不是错误
    ctx?.logger?.error('启动失败:', err?.stack || err?.message)
    // 打包后没有控制台：必须落盘 + 弹窗，否则用户只看到"程序一闪就没了"。
    // 自检/界面检查模式保持静默（它们由脚本读取退出码与报告）。
    reportBootFailure({
      dialog,
      userDataDir: app.getPath('userData'),
      err,
      silent: MODE !== 'normal'
    })
    app.quit()
  })

app.on('activate', () => {
  // 退出流程中不再重建窗口：数据库此时可能已释放
  if (tornDown) return
  if (BrowserWindow.getAllWindows().length === 0 && ctx) {
    const win = createMainWindow(ctx)
    ctx.setMainWindow(win)
  }
})

app.on('window-all-closed', () => {
  // Windows 收银机常驻托盘；只有显式退出才真正结束进程
  if (quitting) {
    app.quit()
    return
  }
  ctx?.logger?.info('所有窗口已关闭，程序驻留托盘')
})

app.on('before-quit', () => {
  quitting = true
})

app.on('will-quit', () => {
  teardown()
})

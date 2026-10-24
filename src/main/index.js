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

import { app, BrowserWindow } from 'electron'
import path from 'node:path'
import { createAppContext } from './app-context.js'
import { createMainWindow, createTray } from './windows.js'
import { createIpcRegistry } from './ipc/registry.js'
import { registerAllIpc } from './ipc/index.js'
import { describePaths, paths } from './resolve.js'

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

async function bootstrap() {
  ctx = await createAppContext({ dev: isDev, configDir: paths.configDir() })
  ctx.logger.info(`启动模式=${MODE} | 路径解析: ${JSON.stringify(describePaths())}`)

  const ipc = createIpcRegistry(ctx)
  ctx.ipc = ipc
  registerAllIpc(ipc, ctx)

  // 只读自检：不开窗口
  if (MODE === 'selftest') {
    const { runSelfTest } = await import('./selftest.js')
    const report = await runSelfTest(ctx, { outDir: ctx.paths.userDataDir })
    quitting = true
    setTimeout(() => app.exit(report.failed ? 1 : 0), 300)
    return
  }

  const win = createMainWindow(ctx)
  ctx.setMainWindow(win)

  // 界面自检：加载后检查渲染结果并退出
  if (MODE === 'guicheck') {
    const { checkRenderer } = await import('./gui-check.js')
    const result = await checkRenderer(ctx, win)
    quitting = true
    setTimeout(() => app.exit(result.ok ? 0 : 1), 200)
    return
  }

  tray = createTray(ctx, win, {
    onQuit: () => {
      quitting = true
      app.quit()
    }
  })

  ctx.logger.info(`资料自检: ${JSON.stringify(ctx.store.summary())}`)
}

app
  .whenReady()
  .then(bootstrap)
  .catch((err) => {
    const message = err?.stack || err?.message || String(err)
    console.error('[fatal] 启动失败:', message)
    ctx?.logger?.error('启动失败:', message)
    app.quit()
  })

app.on('activate', () => {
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
  try {
    tray?.destroy()
    tray = null
    ctx?.ipc?.dispose()
    ctx?.dispose()
  } catch (err) {
    console.error('[fatal] 退出清理失败:', err?.message)
  }
})

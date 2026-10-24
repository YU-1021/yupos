/**
 * 窗口与托盘管理。
 * 收银机通常单人使用，窗口状态（尺寸、最大化）持久化在 setting 表，重启后保持。
 */

import { BrowserWindow, Menu, Tray, app, shell } from 'electron'
import path from 'node:path'
import { paths } from './resolve.js'

const WINDOW_STATE_KEY = 'ui.windowState'

function loadWindowState(store) {
  const saved = store?.getSettingJson(WINDOW_STATE_KEY, null)
  return {
    width: Number(saved?.width) || 1366,
    height: Number(saved?.height) || 850,
    isMaximized: !!saved?.isMaximized
  }
}

function saveWindowState(store, win) {
  if (!store || !win || win.isDestroyed()) return
  const bounds = win.getNormalBounds?.() || win.getBounds()
  store.setSetting(WINDOW_STATE_KEY, {
    width: bounds.width,
    height: bounds.height,
    isMaximized: win.isMaximized()
  })
}

export function createMainWindow(ctx) {
  const state = loadWindowState(ctx.store)
  const preload = paths.preload()
  if (!preload) {
    ctx.logger.error('未找到 preload 产物，请先执行 npm run build（或确认 out/preload/index.cjs 存在）')
  }

  const win = new BrowserWindow({
    width: state.width,
    height: state.height,
    minWidth: 1024,
    minHeight: 700,
    show: false,
    autoHideMenuBar: true,
    backgroundColor: '#f5f6f8',
    icon: paths.icon() || undefined,
    title: `${ctx.config.app.shopName}收银系统`,
    webPreferences: {
      preload: preload || undefined,
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: false,
      spellcheck: false,
      backgroundThrottling: false
    }
  })

  if (state.isMaximized) win.maximize()

  const rendererUrl = process.env.ELECTRON_RENDERER_URL
  if (rendererUrl) {
    ctx.logger.info(`加载开发态渲染页面: ${rendererUrl}`)
    win.loadURL(rendererUrl)
    win.webContents.openDevTools({ mode: 'detach' })
  } else {
    const indexHtml = paths.rendererIndex()
    if (!indexHtml) {
      ctx.logger.error('未找到渲染页面产物 out/renderer/index.html，请先执行 npm run build')
    } else {
      ctx.logger.info(`加载渲染页面: ${indexHtml}`)
      win.loadFile(indexHtml)
    }
  }

  win.once('ready-to-show', () => {
    win.show()
    ctx.logger.info('主窗口已显示')
  })

  win.webContents.on('did-fail-load', (_e, code, desc) => {
    ctx.logger.error(`渲染页面加载失败 [${code}] ${desc}`)
  })

  win.webContents.setWindowOpenHandler(({ url }) => {
    shell.openExternal(url).catch(() => {})
    return { action: 'deny' }
  })

  let saveTimer = null
  const scheduleSave = () => {
    clearTimeout(saveTimer)
    saveTimer = setTimeout(() => saveWindowState(ctx.store, win), 500)
  }
  win.on('resize', scheduleSave)
  win.on('maximize', scheduleSave)
  win.on('unmaximize', scheduleSave)

  win.on('close', () => saveWindowState(ctx.store, win))
  win.on('closed', () => {
    ctx.mainWindow = null
  })

  return win
}

/** 托盘：收银机长期运行，需要最小化到托盘而非误退出 */
export function createTray(ctx, win, { onQuit } = {}) {
  const icon = paths.icon()
  if (!icon) {
    ctx.logger.warn('未找到托盘图标 resources/icon.ico，跳过托盘创建')
    return null
  }
  const tray = new Tray(icon)
  tray.setToolTip(`${ctx.config.app.shopName}收银系统`)
  tray.setContextMenu(
    Menu.buildFromTemplate([
      { label: '显示主界面', click: () => win?.show() },
      { label: '重新加载界面', click: () => win?.webContents.reload() },
      { type: 'separator' },
      {
        label: '打开日志目录',
        click: () => shell.openPath(ctx.paths.logsDir).catch(() => {})
      },
      {
        label: '打开数据目录',
        click: () => shell.openPath(path.dirname(ctx.paths.dbFile)).catch(() => {})
      },
      { type: 'separator' },
      { label: '退出程序', click: () => (onQuit ? onQuit() : app.quit()) }
    ])
  )
  tray.on('double-click', () => win?.show())
  return tray
}

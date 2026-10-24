/**
 * 界面自检：在真实窗口中逐页导航，确认
 *   1) 预加载桥（window.yupos）已注入
 *   2) Vue 应用已挂载
 *   3) 每个业务页面都能渲染出实际内容（#app 有子节点）
 *   4) 渲染进程无未捕获错误 / 控制台错误
 * 完成后自动退出，供交付前验收使用。
 *
 * 触发：YUPOS_GUI_CHECK=1
 */

/** 逐页检查的探针：由主进程在页面上下文里求值 */
const PROBE = `(() => {
  const app = document.getElementById('app')
  const bridge = window.yupos || window.electronAPI || null
  return {
    title: document.title,
    hash: location.hash,
    hasBridge: !!bridge,
    bridgeKeys: bridge ? Object.keys(bridge) : [],
    mounted: !!app && app.children.length > 0,
    childCount: app ? app.children.length : 0,
    textLength: app ? (app.innerText || '').length : 0,
    textSample: (app ? app.innerText : '').replace(/\\s+/g, ' ').slice(0, 120),
    navItems: document.querySelectorAll('.nav-item').length,
    isLoginGate: !!document.querySelector('.gate')
  }
})()`

/** 需要逐页渲染检查的路由（登录后会显示真实内容） */
const ROUTES = [
  { hash: '#/dashboard', name: '自检面板', expect: '自检' },
  { hash: '#/order', name: '点单', expect: '点单' },
  { hash: '#/cashier', name: '收银', expect: '收款' },
  { hash: '#/orders', name: '订单管理', expect: '订单' },
  { hash: '#/menu', name: '菜单管理', expect: '菜品' },
  { hash: '#/printers', name: '打印机设置', expect: '打印机' },
  { hash: '#/settings', name: '系统设置', expect: '门店' }
]

export async function checkRenderer(ctx, win) {
  const errors = []
  const consoleErrors = []

  // Electron 45 起 console-message 改为单参数事件对象，用事件参数形状区分新旧签名
  win.webContents.on('console-message', (...args) => {
    let level
    let message
    let line
    let source
    if (args.length === 1 || (args[0] && typeof args[0] === 'object' && 'message' in args[0])) {
      const e = args[0]
      level = e.level
      message = e.message
      line = e.lineNumber
      source = e.sourceId
    } else {
      level = args[1]
      message = args[2]
      line = args[3]
      source = args[4]
    }
    const isError = level === 3 || level === 'error'
    if (isError) consoleErrors.push(`${message} (${source}:${line})`)
  })
  win.webContents.on('render-process-gone', (_e, details) => {
    errors.push(`渲染进程崩溃: ${JSON.stringify(details)}`)
  })
  win.webContents.on('did-fail-load', (_e, code, desc) => {
    errors.push(`页面加载失败 [${code}] ${desc}`)
  })

  const loaded = await new Promise((resolve) => {
    const timer = setTimeout(() => resolve(false), 20000)
    win.webContents.once('did-finish-load', () => {
      clearTimeout(timer)
      resolve(true)
    })
  })

  // 给 Vue 挂载与首屏 IPC 调用留出时间
  await new Promise((r) => setTimeout(r, 3000))

  const baseProbe = await evalProbe(win)
  const pages = []

  // 登录门会挡住业务页面，先自动登录默认操作员再逐页检查
  const loggedIn = await autoLogin(win)
  if (loggedIn) await new Promise((r) => setTimeout(r, 800))

  for (const route of ROUTES) {
    const probe = await navigateAndProbe(win, route.hash)
    const ok =
      !!probe &&
      probe.mounted &&
      probe.textLength > 20 &&
      !probe.isLoginGate
    pages.push({
      ...route,
      ok,
      mounted: probe?.mounted ?? false,
      textLength: probe?.textLength ?? 0,
      title: probe?.title ?? '',
      textSample: probe?.textSample ?? ''
    })
  }

  const allPagesOk = pages.every((p) => p.ok)
  const ok =
    loaded &&
    !!baseProbe?.hasBridge &&
    !!baseProbe?.mounted &&
    errors.length === 0 &&
    consoleErrors.length === 0 &&
    allPagesOk

  const report = {
    ok,
    loaded,
    loggedIn,
    probe: baseProbe,
    pages,
    errors,
    consoleErrors
  }
  console.log(`GUI_CHECK_RESULT ${JSON.stringify(report)}`)

  const fs = await import('node:fs')
  const path = await import('node:path')
  try {
    fs.writeFileSync(
      path.join(ctx.paths.userDataDir, 'gui-check-report.json'),
      JSON.stringify(report, null, 2),
      'utf8'
    )
  } catch {
    /* 忽略 */
  }
  return report
}

async function evalProbe(win) {
  try {
    return await win.webContents.executeJavaScript(PROBE, true)
  } catch {
    return null
  }
}

/** 自动登录默认操作员，否则业务页面会被登录门挡住 */
async function autoLogin(win) {
  const script = `
    (async () => {
      const app = document.getElementById('app')
      const gate = document.querySelector('.gate')
      if (!gate) return { skipped: true }
      const select = gate.querySelector('select')
      if (select && select.options.length) {
        select.selectedIndex = 0
        select.dispatchEvent(new Event('change', { bubbles: true }))
      }
      const input = gate.querySelector('input[type=password]')
      if (input) {
        const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set
        setter.call(input, '1234')
        input.dispatchEvent(new Event('input', { bubbles: true }))
      }
      const btn = gate.querySelector('button')
      if (btn) btn.click()
      await new Promise(r => setTimeout(r, 1200))
      return { clicked: !!btn, gateGone: !document.querySelector('.gate') }
    })()
  `
  try {
    return await win.webContents.executeJavaScript(script, true)
  } catch (err) {
    return { error: err?.message }
  }
}

/** 切入指定路由并等待渲染后取探针 */
async function navigateAndProbe(win, hash) {
  try {
    await win.webContents.executeJavaScript(
      `(() => { location.hash = ${JSON.stringify(hash)}; return true })()`,
      true
    )
    await new Promise((r) => setTimeout(r, 900))
    return await evalProbe(win)
  } catch {
    return null
  }
}

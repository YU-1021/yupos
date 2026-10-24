/**
 * 界面自检：在真实窗口中确认
 *   1) 预加载桥（window.yupos）已注入
 *   2) Vue 应用已挂载（#app 内有实际节点）
 *   3) 渲染进程无未捕获错误 / 控制台错误
 * 完成后自动退出，供 CI 或交付前验收使用。
 *
 * 触发：YUPOS_GUI_CHECK=1
 */

const PROBE = `(() => {
  const app = document.getElementById('app')
  const bridge = window.yupos || window.electronAPI || null
  return {
    title: document.title,
    url: location.href,
    hasBridge: !!bridge,
    bridgeKeys: bridge ? Object.keys(bridge) : [],
    mounted: !!app && app.children.length > 0,
    childCount: app ? app.children.length : 0,
    textSample: (app ? app.innerText : '').replace(/\\s+/g, ' ').slice(0, 200),
    sidebarItems: document.querySelectorAll('.nav-item').length,
    isLoginGate: !!document.querySelector('.gate')
  }
})()`

export async function checkRenderer(ctx, win) {
  const errors = []
  const consoleErrors = []

  win.webContents.on('console-message', (_e, level, message, line, source) => {
    // level: 0=verbose 1=info 2=warning 3=error
    if (level >= 3) consoleErrors.push(`${message} (${source}:${line})`)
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
  await new Promise((r) => setTimeout(r, 3500))

  let probe = null
  try {
    probe = await win.webContents.executeJavaScript(PROBE, true)
  } catch (err) {
    errors.push(`执行探针失败: ${err?.message}`)
  }

  const ok =
    loaded &&
    !!probe?.hasBridge &&
    !!probe?.mounted &&
    errors.length === 0 &&
    consoleErrors.length === 0

  const report = { ok, loaded, probe, errors, consoleErrors }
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

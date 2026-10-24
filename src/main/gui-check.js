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
  const txt = app ? (app.innerText || '') : ''
  return {
    title: document.title,
    hash: location.hash,
    hasBridge: !!bridge,
    bridgeKeys: bridge ? Object.keys(bridge) : [],
    mounted: !!app && app.children.length > 0,
    childCount: app ? app.children.length : 0,
    textLength: txt.length,
    textSample: txt.replace(/\\s+/g, ' ').slice(0, 120),
    navItems: document.querySelectorAll('.nav-item').length,
    isLoginGate: !!document.querySelector('.gate'),
    // 各页面的关键元素（用于确认功能真的挂上了，而不只是页面非空）
    marks: {
      customDishBox: !!document.querySelector('.custom'),          // 点单：临时菜品
      tablePresets: document.querySelectorAll('.tbtn').length,     // 桌号快选
      cartRows: document.querySelectorAll('.cart tbody tr').length,// 点单：明细行
      payTabs: document.querySelectorAll('.right .tabs button').length, // 收银：收款方式
      authCodeInput: !!document.querySelector('input.ime-off.big'),// 收银：付款码输入
      qrBox: !!document.querySelector('.qr-box'),                  // 收银：静态码区
      openList: document.querySelectorAll('.open-item, .order-item').length, // 挂单/待收款列表
      ticketRows: document.querySelectorAll('.ticket-row').length,  // 点单：厨房工单列表（补打入入口）
      quickBtn: txt.includes('快捷收款')
    },
    features: ['临时菜品', '退菜', '打加菜单', '打退菜单', '送未出过的单'].filter((f) => txt.includes(f))
  }
})()`

/** 需要逐页渲染检查的路由（登录后会显示真实内容） */
const ROUTES = [
  { hash: '#/dashboard', name: '自检面板', expect: '自检' },
  {
    hash: '#/order',
    name: '点单',
    expect: '点单',
    // 取一张待处理单进改单态，这样加菜/退菜按钮才会渲染，能一并验证新功能
    setup: 'prepareOrderPage',
    require: (p) =>
      p.marks.customDishBox &&
      p.marks.tablePresets >= 12 &&
      p.marks.ticketRows >= 1 &&
      p.features.includes('临时菜品') &&
      p.features.includes('退菜') &&
      p.features.includes('打加菜单') &&
      p.features.includes('打退菜单')
  },
  {
    hash: '#/cashier',
    name: '收银',
    expect: '收款',
    // 收款方式区只在"有单"时渲染，因此先经 IPC 开一张单再带 orderId 进页面
    setup: 'prepareCashierOrder',
    require: (p) => p.marks.payTabs >= 2 && p.marks.qrBox
  },
  { hash: '#/orders', name: '订单管理', expect: '订单' },
  { hash: '#/menu', name: '菜单管理', expect: '菜品' },
  { hash: '#/printers', name: '打印机设置', expect: '打印机' },
  { hash: '#/settings', name: '系统设置', expect: '门店' }
]

/**
 * 点单页准备：确保库里有待处理单，并带 orderId 进入改单态。
 * 改单态才会渲染"退菜/打加菜单/打退菜单"等按钮，因此必须先备好数据。
 * 注意：点单页在收银页之前检查，此时库里可能还没有单，所以要自己建。
 */
async function prepareOrderPage(ctx) {
  let existing = ctx.db.get("SELECT id FROM \"order\" WHERE status = 'PENDING' ORDER BY id DESC LIMIT 1")
  if (!existing) {
    const created = await createPendingOrder(ctx)
    if (!created) return null
    existing = { id: created.orderId }
  }
  // 造出一次"加菜 + 退菜"，这样页面上才会出现加菜/退菜区块与工单列表
  const dishRow = ctx.db.get('SELECT id FROM dish WHERE is_enabled = 1 LIMIT 1')
  const firstItem = ctx.db.get('SELECT id, qty FROM order_item WHERE order_id = ? ORDER BY id LIMIT 1', [
    existing.id
  ])
  if (dishRow) {
    await ctx.ipc.invoke('order:addItems', {
      orderId: existing.id,
      items: [{ dishId: dishRow.id, qty: 1 }]
    })
  }
  if (firstItem && firstItem.qty > 0) {
    await ctx.ipc.invoke('order:voidItem', {
      orderId: existing.id,
      itemId: firstItem.id,
      qty: 1,
      reason: '界面自检用'
    })
  }
  // 出一批厨房单，页面上才会出现工单列表与补打按钮
  await ctx.ipc.invoke('print:kitchen', { orderId: existing.id })
  return { hash: `#/order?orderId=${existing.id}`, orderId: existing.id }
}

/**
 * 收银页准备：确保有可收款的单，并带 orderId 进入结算态。
 * 收款方式区只在"有单"时渲染，因此必须先备好数据。
 */
async function prepareCashierOrder(ctx) {
  const existing = ctx.db.get("SELECT id FROM \"order\" WHERE status = 'PENDING' ORDER BY id DESC LIMIT 1")
  if (existing) return { hash: `#/cashier?orderId=${existing.id}`, orderId: existing.id }
  const created = await createPendingOrder(ctx)
  if (!created) return null
  return { hash: `#/cashier?orderId=${created.orderId}`, orderId: created.orderId }
}

/**
 * 经真实 IPC 开一张待支付单（含临时菜品）。
 * 顺带验证了 order:create + isCustom 临时菜品链路。
 */
async function createPendingOrder(ctx) {
  const category = ctx.db.get('SELECT id FROM category ORDER BY id LIMIT 1')
  if (!category) return null
  let dish = ctx.db.get('SELECT id FROM dish WHERE category_id = ? AND is_enabled = 1 LIMIT 1', [category.id])
  if (!dish) {
    const created = ctx.store.insert('dish', {
      category_id: category.id,
      name: `自检菜${Date.now().toString().slice(-5)}`,
      price_cent: 2800,
      print_kitchen: 1
    })
    dish = { id: created.id }
  }
  const res = await ctx.ipc.invoke('order:create', {
    tableNo: '3',
    items: [
      { isCustom: true, name: '临时加料', priceCent: 500, qty: 1 },
      { dishId: dish.id, qty: 2 }
    ]
  })
  if (!res?.ok) return null
  return { orderId: res.data.order.id }
}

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

  // 准备函数表：路由声明 setup 名字即可，便于新增页面复用
  const SETUPS = { prepareCashierOrder, prepareOrderPage }

  for (const route of ROUTES) {
    let hash = route.hash
    if (route.setup && SETUPS[route.setup]) {
      const prepared = await SETUPS[route.setup](ctx).catch((err) => {
        errors.push(`${route.name}页准备失败: ${err?.message}`)
        return null
      })
      if (prepared) hash = prepared.hash
    }
    const probe = await navigateAndProbe(win, hash)
    const baseOk = !!probe && probe.mounted && probe.textLength > 20 && !probe.isLoginGate
    const extraOk = route.require ? route.require(probe) : true
    pages.push({
      ...route,
      hash,
      setup: undefined,
      require: undefined,
      ok: baseOk && extraOk,
      mounted: probe?.mounted ?? false,
      textLength: probe?.textLength ?? 0,
      title: probe?.title ?? '',
      textSample: probe?.textSample ?? '',
      marks: probe?.marks ?? null,
      features: probe?.features ?? [],
      failReason: !baseOk ? '页面未渲染出内容' : !extraOk ? '关键元素缺失' : ''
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

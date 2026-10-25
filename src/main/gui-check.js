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
    /**
     * 界面上的错误提示（toast）。
     *
     * 加这条的原因：渲染层的异常常被 api 层 catch 住、转成 toast 显示，
     * 既不是 console.error 也不是未捕获异常 —— 之前的检测完全看不到，
     * 页面看起来"正常"，实际上一进来自检就失败（真实踩过：
     * api.app.outputDir() 写错导致「自检失败：Cannot read properties of undefined」）。
     */
    toasts: [...document.querySelectorAll('.toast')].map((t) => (t.innerText || '').replace(/\\s+/g, ' ').trim()),
    errorToasts: [...document.querySelectorAll('.toast.error')].map((t) =>
      (t.innerText || '').replace(/\\s+/g, ' ').trim()
    ),
    /**
     * 布局体检：兄弟面板之间是否互相重叠。
     *
     * 加这条的原因：上一轮把 .cols 做成"填满视口 + 子列各自滚动"后，
     * 长表单页（设置、打印机设置）的面板被流量高度裁掉、叠在了一起，
     * 表现为"后面的设置被挡住了"——而当时的断言只看元素是否存在，
     * 完全抓不到这种问题。
     */
    layout: (() => {
      // 同一父容器下的 .panel 视为兄弟，两两比较是否相交
      const panels = [...document.querySelectorAll('.panel')]
      const overlaps = []
      for (let i = 0; i < panels.length; i++) {
        for (let j = i + 1; j < panels.length; j++) {
          const a = panels[i]
          const b = panels[j]
          if (a.parentElement !== b.parentElement) continue
          const ra = a.getBoundingClientRect()
          const rb = b.getBoundingClientRect()
          const ox = Math.min(ra.right, rb.right) - Math.max(ra.left, rb.left)
          const oy = Math.min(ra.bottom, rb.bottom) - Math.max(ra.top, rb.top)
          // 允许 1px 取整误差；只有真正相交才算重叠
          if (ox > 1 && oy > 1) overlaps.push(Math.round(Math.min(ox, oy)))
        }
      }

      /**
       * 找到真正的滚动容器：从 .page 往上找到第一个可滚动的祖先
       * （本应用里是外壳的 .content，它有 overflow:auto）。
       */
      const scrollerOf = (el) => {
        let cur = el
        while (cur && cur !== document.documentElement) {
          const cs = getComputedStyle(cur)
          if (cs.overflowY === 'auto' || cs.overflowY === 'scroll') {
            if (cur.scrollHeight > cur.clientHeight + 2) return cur
          }
          cur = cur.parentElement
        }
        return null
      }
      const page = document.querySelector('.page') || document.querySelector('.content') || document.body
      const scroller = scrollerOf(page)
      const reachable = !scroller || scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 2

      /**
       * 被裁掉的内容：元素内容比自身高，但 overflow 是 hidden/clip
       * —— 用户再怎么滚也看不到，这就是"后面的设置被挡住了"的根因。
       */
      const clipped = []
      for (const el of [page, ...page.querySelectorAll('*')]) {
        const cs = getComputedStyle(el)
        if (cs.overflowY !== 'hidden' && cs.overflowY !== 'clip') continue
        if (el.scrollHeight > el.clientHeight + 4 && el.clientHeight > 0) {
          const cls = el.className ? String(el.className).split(' ').filter(Boolean).join('.') : ''
          clipped.push({
            sel: cls ? '.' + cls : el.tagName,
            lost: el.scrollHeight - el.clientHeight
          })
        }
      }

      return {
        panelCount: panels.length,
        overlaps,
        maxOverlap: overlaps.length ? Math.max(...overlaps) : 0,
        pageScrollable: !!page && page.classList.contains('page-scroll'),
        /** 外层滚动容器能否滚到底（一开始应停在顶部，所以这里只看"有没有滚动条"） */
        scroller: scroller
          ? {
              sel: scroller.className ? '.' + String(scroller.className).split(' ').filter(Boolean).join('.') : scroller.tagName,
              contentH: scroller.scrollHeight,
              viewH: scroller.clientHeight,
              atTop: scroller.scrollTop < 2
            }
          : null,
        pageContentH: page.scrollHeight,
        pageViewH: page.clientHeight,
        clipped,
        clippedCount: clipped.length
      }
    })(),
    // 各页面的关键元素（确认功能真的挂上了，而不只是页面非空）
    marks: {
      menuBrowser: !!document.querySelector('.dish-grid'),         // 选菜区
      cartPanel: !!document.querySelector('.cart-panel'),           // 明细清单（统一展示入口）
      cartRows: document.querySelectorAll('.cart-panel .cart tbody tr').length,
      tablePresets: document.querySelectorAll('.tbtn').length,      // 桌号快选
      openList: document.querySelectorAll('.order-item').length,    // 挂单/待收款列表
      voidedFold: !!document.querySelector('.voided-fold'),         // 已退记录折叠区
      ticketFold: !!document.querySelector('.tickets'),             // 厨房工单折叠区
      modeSwitch: (() => {
        // 运行模式开关（在微信支付面板内）：两个按钮 + 有状态类
        const btns = [...document.querySelectorAll('.switch button')]
        const modeBtns = btns.filter(
          (b) => (b.innerText || '').includes('生产模式') || (b.innerText || '').includes('模拟模式')
        )
        return modeBtns.length
      })(),
      modeOn: (() => {
        const on = [...document.querySelectorAll('.switch button.on')].find(
          (b) => (b.innerText || '').includes('生产模式') || (b.innerText || '').includes('模拟模式')
        )
        return on ? (on.innerText || '').trim() : ''
      })(),
      payTabs: document.querySelectorAll('.right .tabs button').length,
      /** 收银台只保留扫码收款：必须有付款码输入框，且不该再出现二维码区 */
      scanInput: !!document.querySelector('input[placeholder*="付款码"]'),
      qrBox: !!document.querySelector('.qr-box'),
      /** 订单管理：列表必须有独立滚动区 + 分页条（订单量大时靠这两样） */
      orderListScroll: !!document.querySelector('.list-scroll'),
      orderPagerButtons: document.querySelectorAll('.pager button').length,
      orderSummaryCells: document.querySelectorAll('.stats .stat').length,
      /**
       * 列表是否"装不下且能滚"。
       * 只判断元素存在不够：曾经的 bug 就是列表没有滚动区，
       * 单子多了直接超出视口被裁掉，看起来"页面不能滚动"。
       */
      orderListScrollable: (() => {
        const el = document.querySelector('.list-scroll')
        if (!el) return false
        const canScroll = ['auto', 'scroll'].includes(getComputedStyle(el).overflowY)
        return canScroll && el.scrollHeight > el.clientHeight + 4
      })(),
      quickBtn: txt.includes('新单收款')
    },
    // 按钮收敛的验证点：主操作应只有少量几个
    actionButtons: [...document.querySelectorAll('.actions button, .more-menu button')]
      .map((b) => (b.innerText || '').replace(/\\s+/g, ' ').trim())
      .filter(Boolean),
    /** 详情页操作区按钮总数（收敛验证用，含图标类空文本按钮） */
    actionButtonCount: document.querySelectorAll('.actions button').length,
    features: ['临时菜品', '退菜', '出单到厨房', '加菜', '已退'].filter((f) => txt.includes(f)),
    /** 旧版平铺的打印按钮，重构后不应再出现 */
    /**
     * 旧版"把厨房单拆成多个按钮"的痕迹。
     * 注意：**「打加菜单」不在此列** —— 现在它是打给顾客核对的加菜单（无价格），
     * 是需求要保留的功能；旧的厨房加菜单已并入「出单到厨房」。
     */
    legacyButtons: ['打退菜单', '送未出过的单', '补打厨房单'].filter((t) => txt.includes(t))
  }
})()`

/** 需要逐页渲染检查的路由（登录后会显示真实内容） */
const ROUTES = [
  { hash: '#/dashboard', name: '自检面板', expect: '自检' },
  {
    hash: '#/order',
    name: '点单',
    expect: '点单',
    // 纯选菜页面：要有菜单浏览与购物车，不能有旧版的"改单"按钮
    require: (p) => p.marks.menuBrowser && p.marks.cartPanel && p.marks.tablePresets >= 12
  },
  {
    // 订单详情页：加菜/退菜/出单到厨房都在这里
    hash: '#/order/0',
    name: '订单详情',
    setup: 'prepareOrderDetail',
    // 必须：明细有行 + 出现新的合并按钮 + 旧版平铺的打印按钮已消失 + 按钮数收敛
    // 另外：待支付单打的是「出菜单」（无价格），不能再出现「打顾客小票」
    require: (p) =>
      p.marks.cartPanel &&
      p.marks.cartRows >= 1 &&
      p.features.includes('退菜') &&
      p.features.includes('出单到厨房') &&
      p.legacyButtons.length === 0 &&
      p.actionButtonCount >= 1 &&
      p.actionButtonCount <= 5 &&
      !p.actionButtons.some((l) => l.includes('顾客小票')) &&
      p.actionButtons.some((l) => l.includes('出菜单'))
  },  {
    hash: '#/cashier',
    name: '收银',
    expect: '收款',
    setup: 'prepareCashierOrder',
    // 只剩扫码收款：有付款码输入框、没有二维码区（静态码已移除）
    require: (p) => p.marks.scanInput && !p.marks.qrBox && p.marks.cartPanel
  },
  { hash: '#/orders', name: '订单管理', expect: '订单',
    setup: 'prepareOrdersPage',
    // 列表要能滚动、要有分页（为大量订单准备）、汇总格子至少 5 个
    require: (p) =>
      p.marks.orderListScroll &&
      p.marks.orderListScrollable &&
      p.marks.orderPagerButtons >= 4 &&
      p.marks.orderSummaryCells >= 5
  },
  { hash: '#/menu', name: '菜单管理', expect: '菜品' },
  { hash: '#/printers', name: '打印机设置', expect: '打印机' },
  {
    hash: '#/settings',
    name: '系统设置',
    expect: '门店',
    // 运行模式开关必须渲染出来（两个按钮，且有一个处于选中态）
    require: (p) => p.marks.modeSwitch === 2 && ['生产模式', '模拟模式'].includes(p.marks.modeOn)
  }
]

/**
 * 订单详情页准备：确保库里有待处理单，并造出一次"加菜 + 退菜 + 出单"，
 * 这样详情页上才会同时出现明细清单、已退折叠区与厨房工单折叠区。
 * 详情页在点单页之后检查，但库里可能还没有单，所以自己兜底建一张。
 */
async function prepareOrderDetail(ctx) {
  let existing = ctx.db.get("SELECT id FROM \"order\" WHERE status = 'PENDING' ORDER BY id DESC LIMIT 1")
  if (!existing) {
    const created = await createPendingOrder(ctx)
    if (!created) return null
    existing = { id: created.orderId }
  }
  const dishRow = ctx.db.get('SELECT id FROM dish WHERE is_enabled = 1 LIMIT 1')
  const firstItem = ctx.db.get('SELECT id, qty FROM order_item WHERE order_id = ? ORDER BY id LIMIT 1', [
    existing.id
  ])
  // 加菜：让清单里出现带"加"标签的行
  if (dishRow) {
    await ctx.ipc.invoke('order:addItems', {
      orderId: existing.id,
      items: [{ dishId: dishRow.id, qty: 1 }]
    })
  }
  // 退菜：让已退折叠区出现，并验证"退菜折进原行"
  if (firstItem && firstItem.qty > 0) {
    await ctx.ipc.invoke('order:voidItem', {
      orderId: existing.id,
      itemId: firstItem.id,
      qty: 1,
      reason: '界面自检用'
    })
  }
  // 出一批厨房单，让工单折叠区出现
  await ctx.ipc.invoke('print:kitchen', { orderId: existing.id })
  return { hash: `#/order/${existing.id}`, orderId: existing.id }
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
 * 订单管理页准备：造足够多的订单，验证"订单多了列表能滚动、能翻页"。
 *
 * 加这一步的原因：曾经订单列表没有独立滚动区，
 * 单子一多就超出视口被裁掉（看起来就是"页面不能滚动"）。
 * 只断言分页元素存在不够，必须让列表真的溢出并滚到底。
 */
async function prepareOrdersPage(ctx) {
  const today = new Date().toISOString().slice(0, 10)
  const existing = Number(
    ctx.db.scalar("SELECT COUNT(*) FROM \"order\" WHERE substr(created_at,1,10) = ?", [today]) || 0
  )
  const need = Math.max(0, 40 - existing)
  if (need > 0) {
    const op = ctx.db.get('SELECT id FROM operator ORDER BY id LIMIT 1')
    const dish = ctx.db.get('SELECT id FROM dish ORDER BY id LIMIT 1')
    ctx.db.tx(() => {
      for (let i = 0; i < need; i++) {
        const { id } = ctx.store.insert('order', {
          order_no: `GUICHK${String(i).padStart(5, '0')}`,
          table_no: String((i % 10) + 1),
          total_cent: 2000 + i,
          paid_cent: 2000 + i,
          status: 'PAID',
          operator_id: op?.id,
          created_at: `${today} 12:00:00`
        })
        if (dish) {
          ctx.store.insert('order_item', {
            order_id: id,
            dish_id: dish.id,
            dish_name: '界面自检菜',
            price_cent: 2000,
            qty: 1,
            amount_cent: 2000,
            change_type: 'NORMAL',
            printed_qty: 1
          })
        }
      }
    })
  }
  return { hash: `#/orders`, orderId: null }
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
  const SETUPS = { prepareCashierOrder, prepareOrderDetail, prepareOrdersPage }
  /** 记录每条错误提示**首次出现在哪一页**，避免跨页重复记账 */
  const firstErrorToastAt = new Map()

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

    /**
     * 硬断言：如果这页需要滚动，就**真的滚到底**，
     * 确认最后一个面板能进入视口 —— 这才等价于"用户能看到最后一项设置"。
     * 前面只测"有没有被裁掉"，这条测"够不够得着"。
     */
    let reachProbe = null
    if (probe?.layout?.scroller) {
      reachProbe = await evalInPage(
        win,
        `(() => {
          const el = document.querySelector('.content') || document.scrollingElement
          if (!el) return { ok: false, reason: '找不到滚动容器' }
          el.scrollTop = el.scrollHeight
          return { ok: true, scrollTop: el.scrollTop, scrollH: el.scrollHeight, clientH: el.clientHeight }
        })()`
      )
      await new Promise((r) => setTimeout(r, 250))
      const bottomProbe = await evalInPage(
        win,
        `(() => {
          const panels = [...document.querySelectorAll('.panel')]
          const last = panels[panels.length - 1]
          if (!last) return { ok: false, reason: '没有面板' }
          const r = last.getBoundingClientRect()
          const vh = window.innerHeight
          return {
            ok: true,
            lastPanelTop: Math.round(r.top),
            lastPanelBottom: Math.round(r.bottom),
            viewportH: vh,
            /** 最后一个面板的底部必须落在视口内 */
            lastPanelVisible: r.bottom <= vh + 2 && r.top >= -2
          }
        })()`
      )
      reachProbe = { ...reachProbe, ...bottomProbe }
    }
    const reachableOk = !probe?.layout?.scroller || reachProbe?.lastPanelVisible === true
    if (!reachableOk) {
      errors.push(
        `${route.name}页滚到底后仍有内容看不到（最后面板底 ${reachProbe?.lastPanelBottom} > 视口 ${reachProbe?.viewportH}）`
      )
    }

    const baseOk = !!probe && probe.mounted && probe.textLength > 20 && !probe.isLoginGate
    const extraOk = route.require ? route.require(probe) : true
    /**
     * 页面上不得残留错误提示（渲染层异常被 catch 后转成的 toast）。
     * 只认**本页产生的**：toast 有生命周期会跨页残留，
     * 若只看"当前 DOM 里有 error toast"，一条报错会被记到后面每一页上。
     */
    const pageErrors = []
    for (const t of probe?.errorToasts || []) {
      if (!firstErrorToastAt.has(t)) firstErrorToastAt.set(t, hash)
      if (firstErrorToastAt.get(t) === hash) pageErrors.push(t)
    }
    const noErrorToast = pageErrors.length === 0
    if (!noErrorToast) {
      errors.push(`${route.name}页出现错误提示：${pageErrors.join(' | ')}`)
    }
    // 布局体检：兄弟面板不得重叠；不得有"内容被 overflow 裁掉"的容器
    const layout = probe?.layout || {}
    const noOverlap = (layout.maxOverlap || 0) <= 1
    const notClipped = (layout.clippedCount || 0) === 0
    const layoutOk = noOverlap && notClipped && reachableOk
    // toast 报错也计入页面结果
    if (!noOverlap) {
      errors.push(`${route.name}页布局重叠：最大重叠 ${layout.maxOverlap}px（后面的设置会被挡住）`)
    }
    if (!notClipped) {
      const worst = (layout.clipped || []).sort((a, b) => b.lost - a.lost)[0]
      errors.push(
        `${route.name}页有内容被裁掉：${worst?.sel || '?'} 隐藏了 ${worst?.lost || 0}px（滚动也看不到）`
      )
    }
    pages.push({
      ...route,
      hash,
      setup: undefined,
      require: undefined,
      ok: baseOk && extraOk && layoutOk && noErrorToast,
      mounted: probe?.mounted ?? false,
      textLength: probe?.textLength ?? 0,
      title: probe?.title ?? '',
      textSample: probe?.textSample ?? '',
      marks: probe?.marks ?? null,
      features: probe?.features ?? [],
      legacyButtons: probe?.legacyButtons ?? [],
      actionButtonCount: probe?.actionButtonCount ?? 0,
      toasts: probe?.toasts ?? [],
      errorToasts: probe?.errorToasts ?? [],
      layout: {
        panelCount: layout.panelCount ?? 0,
        maxOverlap: layout.maxOverlap ?? 0,
        pageScrollable: !!layout.pageScrollable,
        pageContentH: layout.pageContentH ?? 0,
        pageViewH: layout.pageViewH ?? 0,
        scroller: layout.scroller || null,
        clippedCount: layout.clippedCount ?? 0,
        reachable: reachableOk,
        lastPanelBottom: reachProbe?.lastPanelBottom ?? null,
        viewportH: reachProbe?.viewportH ?? null
      },
      failReason: !baseOk
        ? '页面未渲染出内容'
        : !extraOk
          ? '关键元素缺失'
          : !noOverlap
            ? `布局重叠 ${layout.maxOverlap}px`
            : !notClipped
              ? `内容被裁掉 ${(layout.clipped || [])[0]?.lost || 0}px`
              : !reachableOk
                ? '滚到底仍有内容看不到'
                : !noErrorToast
                  ? `界面报错提示: ${(probe?.errorToasts || []).join('/')}`
                  : ''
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

  // 交互专项：先切回订单详情页
  const detailRoute = ROUTES.find((r) => r.name === '订单详情')
  if (detailRoute) {
    const detailPage = pages.find((p) => p.name === '订单详情')
    await navigateAndProbe(win, detailPage?.hash || detailRoute.hash)
  }

  // ── 交互专项 1：操作区不得再有折叠菜单（用户明确要求去掉「更多」）──
  const moreProbe = await evalInPage(
    win,
    `(() => {
      const btns = [...document.querySelectorAll('.actions button')]
      const labels = btns.map((b) => (b.innerText || '').replace(/\\s+/g, ' ').trim()).filter(Boolean)
      return {
        actionCount: btns.length,
        labels,
        hasMoreButton: labels.some((l) => l.includes('更多')),
        hasMoreMenu: !!document.querySelector('.more-menu')
      }
    })()`
  )

  // ── 交互专项 2：退菜按钮必须真的弹出应用内对话框 ──
  // 这条断言来自一个真实 bug：退菜用工 window.prompt 取份数，
  // 而 Electron 渲染进程不支持 prompt（抛 "prompt() is not supported."），
  // 表现为"退单按钮按了没反应"。现在必须弹出 .dlg-mask。
  const voidProbe = await evalInPage(
    win,
    `(() => {
      const all = [...document.querySelectorAll('button')]
      const voids = all.filter((b) => (b.innerText || '').trim() === '退菜')
      if (!voids.length) return { found: false, reason: '列表里没有退菜按钮', totalButtons: all.length }
      const target = voids.find((b) => !b.disabled) || voids[0]
      const r = {
        found: true,
        count: voids.length,
        disabled: target.disabled,
        beforeMask: !!document.querySelector('.dlg-mask')
      }
      target.click()
      r.afterClickMask = !!document.querySelector('.dlg-mask')
      return r
    })()`
  )
  await new Promise((r) => setTimeout(r, 400))
  const dialogProbe = await evalInPage(
    win,
    `(() => {
      const mask = document.querySelector('.dlg-mask')
      const btns = [...document.querySelectorAll('.dlg button')]
      return {
        dialogOpened: !!mask,
        dialogTitle: mask ? (mask.querySelector('h3')?.innerText || '') : '',
        buttons: btns.map((b) => (b.innerText || '').replace(/\\s+/g, ' ').trim()).filter(Boolean)
      }
    })()`
  )
  // 关掉对话框，避免影响后续页面
  await evalInPage(win, `(() => { const b=[...document.querySelectorAll('.dlg button')].find(x=>(x.innerText||'').includes('取消')); if(b) b.click(); return true })()`)

  // ── 交互专项 3：window.prompt 在 Electron 渲染进程里到底可用吗 ──
  // 保留这条探测作为"以后别再用 prompt"的护栏：一旦发现可用性变化也能立刻看到。
  const promptProbe = await evalInPage(
    win,
    `(() => {
      const r = { promptType: typeof window.prompt, threw: null }
      try {
        r.returned = window.prompt('接口自检：请随意输入', '默认值')
      } catch (e) {
        r.threw = String(e && e.message ? e.message : e)
      }
      return r
    })()`
  )
  const promptUsable = promptProbe?.promptType === 'function' && promptProbe.returned !== null && !promptProbe.threw
  const dialogOk = dialogProbe?.dialogOpened === true
  if (!dialogOk) {
    errors.push(
      `退菜按钮未弹出应用内对话框（found=${voidProbe?.found} title=${dialogProbe?.dialogTitle}）`
    )
  }
  // 用户明确要求去掉点单详情页的「更多」按钮：这里把它钉死
  const noMoreOk = moreProbe?.hasMoreButton === false && moreProbe?.hasMoreMenu === false
  if (!noMoreOk) {
    errors.push(`点单详情页仍有「更多」折叠菜单（labels=${(moreProbe?.labels || []).join('/')}）`)
  }

  const report = {
    ok: ok && dialogOk && noMoreOk,
    loaded,
    loggedIn,
    probe: baseProbe,
    pages,
    interactions: {
      actions: moreProbe,
      /** 详情页不应再有任何折叠菜单 */
      noMoreMenu: noMoreOk,
      void: voidProbe,
      dialog: dialogProbe,
      prompt: promptProbe,
      promptUsable,
      /** 输入类操作能不能用 prompt 取参数——不能用就必须走应用内弹窗 */
      verdict: promptUsable ? 'prompt 可用（但仍统一用应用内弹窗）' : 'prompt 不可用，输入一律走应用内弹窗'
    },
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

/** 在页面里执行一段脚本（用于交互专项自检） */
async function evalInPage(win, script) {
  try {
    return await win.webContents.executeJavaScript(script, true)
  } catch (err) {
    return { ok: false, error: err?.message }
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

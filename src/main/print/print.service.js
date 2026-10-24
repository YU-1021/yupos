/**
 * 打印服务。
 *
 * 两类输出：
 *   1. 顾客小票（整合版）—— 结算后打印，只体现有效数量与最终金额
 *   2. 厨房小票（分单）  —— 首单 / 加菜单 / 退菜单，按打印机各出一张，且不含价格
 *
 * ── 厨房单的核心模型：以「工单」为单位留痕 ──────────────────────────────
 * 每生成一张厨房单就在 print_ticket 落一行记录（含菜品快照与文本快照），
 * 补打以工单为对象，因此：
 *   · 补打**绝不改动**任何业务数据（不再回写 printed_qty / 归属），
 *     不会像早期实现那样"补打一次就把已打的行再标一遍"；
 *   · 分得清"哪张单包含哪些菜"，也分得清"哪台打印机成没成功"；
 *   · 打失败的工单会留在列表里标记"未打出"，收银员看得见、点一下就能补打。
 *
 * 归属回写按**每台打印机**分别判定：只有该台机器真正投递成功，
 * 才把它负责的那些行标记为已出单 —— 避免了"三台机器成功一台却全部标成已打"。
 *
 * 投递方式：ESC/POS 字节 → Windows RAW（winspool）。
 * RAW 失败时返回 content 让渲染层走系统打印兜底。
 */

import { printRaw, openCashDrawer, listSystemPrinters } from './raw.windows.js'
import { resolveSimulateDir, writeSimulatedPrint, desktopDir } from './simulate.js'
import { resolveOutputDir } from '../output-paths.js'
import { buildReceiptBuffer, renderReceiptText } from './templates/receipt.js'
import { buildKitchenBuffer, renderKitchenText } from './templates/kitchen.js'
import { buildOrderSlipBuffer, renderOrderSlipText, SLIP_TYPE } from './templates/order-slip.js'
import { badRequest, notFound } from '../util/errors.js'
import { formatDateTime } from '../util/time.js'
import { encodingAvailable, DEFAULT_ENCODING } from './encoding.js'
import { createBuilder, ALIGN, money } from './escpos.js'
import { CHANGE_TYPE, planKitchenTickets, TICKET_TYPE_TEXT } from '../util/order-items.js'

/** 连续投递多台打印机之间的间隔（毫秒）：防止热敏机丢单 */
const PRINT_GAP_MS = 400
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

/** 多张单合并到一台打印机时，纸间留一句提示，方便撕纸分拣 */
const PRINTER_SEP = '\n\n---------- 换纸 ----------\n\n'

export function createPrintService(ctx) {
  const { logger, config, repos, store, db, emit } = ctx

  /** 取订单 + 明细（含 effective_qty / effective_amount_cent / 工单归属） */
  function loadOrder(orderId) {
    if (!orderId) throw badRequest('缺少订单号')
    const detail = repos.orders.detail(orderId)
    if (!detail?.order) throw notFound('订单不存在')
    return detail
  }

  function operatorName(id) {
    if (!id) return null
    return store.getById('operator', id)?.name || null
  }

  /** 记录打印日志（成功与失败都记，便于现场排查"到底打没打"） */
  function recordPrint(entry) {
    try {
      repos.printJobs.record({ created_at: formatDateTime(), ...entry })
    } catch (err) {
      logger.warn('打印日志落库失败:', err?.message)
    }
    emit?.('event:printResult', entry)
  }

  /** 工单号：K + yyyyMMdd + 6 位序号（按当日计数，便于口头核对） */
  function nextTicketNo() {
    const date = formatDateTime().slice(0, 10).replace(/-/g, '')
    const count = Number(
      db.scalar("SELECT COUNT(*) AS c FROM print_ticket WHERE ticket_no LIKE ?", [`K${date}%`]) || 0
    )
    return `K${date}${String(count + 1).padStart(4, '0')}`
  }

  /** 生成测试页：用于"选好打印机 → 打印测试 → 确认纸宽/中文正常" */
  function buildTestPage({ printerName, paperCols = 32 }) {
    const b = createBuilder({ paperCols })
    b.blank(1)
    b.title('打印测试页', { size: 0x11 })
    b.center('—— yupos 收银系统 ——')
    b.divider('=')
    b.kv('门店', config.app.shopName)
    b.kv('机器号', config.app.machineNo)
    b.kv('打印机', printerName)
    b.kv('纸宽列数', `${paperCols} 列`)
    b.kv('编码', DEFAULT_ENCODING + (encodingAvailable() ? '' : '（不可用，已回退 UTF-8）'))
    b.kv('打印时间', formatDateTime())
    b.divider('=')
    b.text('中文显示：大排档 小炒肉 啤酒 米饭 ￥12.00')
    b.text('对齐测试：')
    b.item('蒜蓉小龙虾（大份）', '2', money(16800))
    b.item('冰镇啤酒', '6', money(3600))
    b.divider()
    b.text('本行应紧贴右侧 →', { align: ALIGN.right })
    b.center('★ 若以上内容清晰、无乱码即配置成功 ★')
    b.blank(2)
    b.barcode('YUPOS-TEST-001', { height: 50 })
    b.blank(2)
    b.cut(0)
    return b.build()
  }

  /**
   * 统一投递：先试 RAW；失败则返回 content 供渲染层用系统打印兜底。
   * @returns {Promise<{ printed:boolean, fallback:boolean, content?:string, message:string }>}
   */
  async function deliver({ printerName, buffer, content }) {
    if (!printerName) {
      return { printed: false, fallback: true, content, message: '未配置打印机，已改用系统打印对话框' }
    }
    try {
      const res = await printRaw(printerName, buffer)
      logger.info(`打印成功 → ${printerName} (${res.bytes} 字节, ${res.costMs}ms)`)
      return { printed: true, fallback: false, printerName, message: '已打印' }
    } catch (err) {
      logger.warn(`RAW 打印失败，回退系统打印：${err?.message}`)
      return {
        printed: false,
        fallback: true,
        content,
        printerName,
        message: `${err?.message || '打印失败'}；已改用系统打印对话框`
      }
    }
  }

  /** 模拟打印是否开启 */
  const simulateOn = () => !!config.printer?.simulate

  /** 模拟打印的输出目录（供界面「打开目录」用） */
  function simulateDirPath() {
    return resolveSimulateDir({ simulateDir: config.printer?.simulateDir })
  }

  /**
   * 投递入口：模拟模式走本地文件，否则走真实打印机。
   * @param {{ printerName:string, buffer:Buffer, content:string, kind:string, label?:string, paperCols?:number }} opts
   */
  async function dispatch({ printerName, buffer, content, kind, label, paperCols }) {
    if (simulateOn()) {
      const written = writeSimulatedPrint({
        kind,
        label,
        printerName: printerName || '(未配置)',
        content,
        buffer,
        paperCols,
        simulateDir: config.printer?.simulateDir
      })
      logger.info(`模拟打印已写出：${written.txtPath}`)
      return {
        printed: true,
        simulated: true,
        filePath: written.txtPath,
        binPath: written.binPath,
        dir: written.dir,
        fallback: false,
        message: `模拟打印已写出到 ${written.txtPath}`
      }
    }
    return deliver({ printerName, buffer, content })
  }

  // ───────────────────────── 出菜单 / 加菜单（前台给顾客核对，无价格）─────────────────────────

  /**
   * 出菜单 / 加菜单。
   *
   * 与「顾客小票」的分工（这是业务上的硬约定）：
   *   出菜单   ：开单后就能打，**不含任何价格**，给服务员上菜核对 / 顾客确认点了什么
   *   加菜单   ：加菜后单独打一张，只列本次新增的菜，同样不含价格
   *   顾客小票 ：**只有结算完成后**才打，带单价、合计与支付方式，给顾客带走
   *
   * @param {{ orderId:number, slipType?:'ORDER'|'ADD', printerName?:string, operatorId?:number }} payload
   */
  async function printOrderSlip(payload = {}) {
    const detail = loadOrder(payload.orderId)
    const slipType = payload.slipType === SLIP_TYPE.ADD ? SLIP_TYPE.ADD : SLIP_TYPE.ORDER

    const printer = payload.printerName
      ? repos.printers.listAll().find((p) => p.name === payload.printerName)
      : repos.printers.defaultReceipt()
    const printerName = printer?.name || payload.printerName || ''
    const cols = printer?.paper_cols || config.receipt.paperCols || 32

    // 出菜单：整单有效菜品（原始行 + 加菜行，已退的自动扣除）
    // 加菜单：只列还没打过加菜单的加菜行
    //
    // 注意：**不按 print_kitchen 过滤**。那个开关只管"送不送厨房"，
    // 而出菜单是给服务员划菜核对的 —— 酒水、纸巾这些不送厨房的东西
    // 同样是服务员要上的，漏掉反而会出错。
    const liveRows = detail.items.filter((r) => r.change_type !== CHANGE_TYPE.VOID)
    const picked =
      slipType === SLIP_TYPE.ADD
        ? liveRows.filter((r) => r.change_type === CHANGE_TYPE.ADD && !r.slip_printed)
        : liveRows

    // 分类排序：按菜单里的分类顺序分组，服务员能一个档口一个档口核对
    const categoryOrder = Object.fromEntries(
      repos.categories.listAll().map((c) => [c.name, Number(c.sort_no ?? 999)])
    )

    const items = picked
      .map((r) => ({
        dish_name: r.dish_name,
        qty: Number(r.effective_qty) || 0,
        remark: r.remark,
        category_name: r.category_name,
        is_addition: r.change_type === CHANGE_TYPE.ADD,
        id: r.id
      }))
      .filter((i) => i.qty > 0)

    if (!items.length) {
      const why =
        slipType === SLIP_TYPE.ADD ? '没有需要打印的加菜（可能已经打过加菜单）' : '本单暂无有效菜品'
      return { printed: false, skipped: true, message: why, tickets: [], slipType }
    }

    const data = {
      shopName: config.app.shopName,
      order: detail.order,
      items,
      slipType,
      categoryOrder,
      cols,
      printTime: formatDateTime(),
      printRemark: config.kitchen?.printRemark !== false
    }
    const content = renderOrderSlipText(data)
    const buffer = buildOrderSlipBuffer(data, { cutMode: printer?.cut_mode ?? 0 })

    const result = await dispatch({
      printerName,
      buffer,
      content,
      kind: slipType === SLIP_TYPE.ADD ? 'slip-add' : 'slip-order',
      label: slipType === SLIP_TYPE.ADD ? '加菜单' : '出菜单',
      paperCols: cols
    })

    // 投递成功才标记：失败时数量还留着，操作员可以再点一次
    const delivered = result.printed || result.simulated || result.fallback
    if (delivered && slipType === SLIP_TYPE.ADD) {
      const ids = picked.map((r) => r.id)
      db.tx(() => {
        for (const id of ids) db.run('UPDATE order_item SET slip_printed = 1 WHERE id = ?', [id])
      })
    }

    recordPrint({
      order_id: detail.order.id,
      job_type: slipType === SLIP_TYPE.ADD ? 'slip_add' : 'slip_order',
      printer_id: printer?.id ?? null,
      printer_name: printerName,
      paper_cols: cols,
      item_count: items.reduce((n, i) => n + i.qty, 0),
      status: delivered ? 'SUCCESS' : 'FAIL',
      err_msg: delivered ? null : result.message,
      operator_id: payload.operatorId ?? null
    })

    logger.info(
      `${slipType === SLIP_TYPE.ADD ? '加菜单' : '出菜单'}：${detail.order.order_no} ${items.length} 项 ` +
        `→ ${printerName || '(未配置打印机)'}${result.simulated ? '（模拟）' : ''}`
    )

    return {
      ...result,
      kind: slipType,
      slipType,
      cols,
      /** 始终带回可打印文本：RAW 失败或模拟模式下，渲染层都要靠它兜底 */
      content: result.content || content,
      itemCount: items.reduce((n, i) => n + i.qty, 0),
      items,
      message: delivered
        ? `${slipType === SLIP_TYPE.ADD ? '加菜单' : '出菜单'}已打印（无价格清单）`
        : result.message
    }
  }

  // ───────────────────────── 顾客小票 ─────────────────────────

  /**
   * 顾客小票（整合版）。**只有结算完成后才能打**——它带单价、合计与支付方式，
   * 是给顾客带走的凭证。未结算的单请用 printOrderSlip（出菜单，不含价格）。
   * @param {{ orderId:number, printerName?:string, operatorId?:number, reprint?:boolean }} payload
   */
  async function printReceipt(payload = {}) {
    const detail = loadOrder(payload.orderId)
    if (detail.order.status !== 'PAID') {
      throw badRequest('顾客小票只在结算后打印；未结算可打「出菜单」（不含价格）')
    }
    const printer = payload.printerName
      ? repos.printers.listAll().find((p) => p.name === payload.printerName)
      : repos.printers.defaultReceipt()
    const printerName = printer?.name || payload.printerName || ''
    const cols = printer?.paper_cols || config.receipt.paperCols || 32

    const data = {
      order: detail.order,
      items: detail.items,
      payments: detail.payments,
      config,
      operatorName: operatorName(detail.order.confirmed_by || detail.order.operator_id),
      reprint: !!payload.reprint
    }
    const content = renderReceiptText(data)
    const buffer = buildReceiptBuffer(data, { cutMode: printer?.cut_mode ?? 0 })

    const result = await dispatch({
      printerName,
      buffer,
      content,
      kind: 'receipt',
      label: payload.reprint ? '补打' : '',
      paperCols: cols
    })

    recordPrint({
      order_id: detail.order.id,
      job_type: 'receipt',
      printer_id: printer?.id ?? null,
      printer_name: printerName,
      paper_cols: cols,
      item_count: detail.summary.qty_total,
      status: result.printed ? 'SUCCESS' : 'FAIL',
      err_msg: result.printed ? null : result.message,
      operator_id: payload.operatorId ?? null
    })

    return { ...result, kind: 'receipt', cols, totalCent: detail.summary.total_cent }
  }

  // ───────────────────────── 厨房小票 ─────────────────────────

  /**
   * 生成并投递厨房单（只出"还没出过工单"的内容）。
   * @param {{ orderId:number, types?:string[], operatorId?:number, printMode?:'AUTO'|'MANUAL' }} payload
   *   types 可只出某类：['ADD'] 只出加菜单、['VOID'] 只出退菜单
   */
  async function printKitchenTickets(payload = {}) {
    const detail = loadOrder(payload.orderId)
    const types = payload.types || [CHANGE_TYPE.NORMAL, CHANGE_TYPE.ADD, CHANGE_TYPE.VOID]
    const printMode = payload.printMode || 'MANUAL'

    // 纯函数规划：首单只取未打部分；加菜/退菜取尚未出过工单的（并同批合并）
    const plan = planKitchenTickets(detail.items)
    const wanted = types.filter((t) => (plan[t] || []).length)

    if (!wanted.length) {
      return {
        kind: 'kitchen',
        printed: false,
        skipped: true,
        tickets: [],
        message: '没有需要送厨房的内容；如需重出已出过的单，请在下方工单列表里补打'
      }
    }

    // 按打印机分组：一行菜品若映射多台机器（一菜多打），每台各出一张
    const groups = new Map() // printerId -> { printer, type -> rows[] }
    for (const type of wanted) {
      for (const row of plan[type]) {
        const targets = repos.dishes.resolveKitchenPrinters({
          kitchen_printer_id: row.kitchen_printer_id,
          category_id: row.category_id
        })
        const list = targets.length ? targets : [null]
        for (const printer of list) {
          const key = printer?.id ?? 0
          if (!groups.has(key)) groups.set(key, { printer, sections: new Map() })
          const sections = groups.get(key).sections
          if (!sections.has(type)) sections.set(type, [])
          sections.get(type).push(row)
        }
      }
    }

    const tickets = []
    let anyPrinted = false
    let dispatched = 0

    for (const { printer, sections } of groups.values()) {
      const cols = printer?.paper_cols || config.kitchen.paperCols || 32
      const printerName = printer?.name || ''
      const printTime = formatDateTime()

      // 多台打印机时，每投递一台之间留一点间隔。
      // 便宜的 58mm 热敏机连续收任务容易丢单/串纸（参考项目也是这么处理的）。
      if (dispatched > 0) await sleep(PRINT_GAP_MS)
      dispatched++

      // 该台机器的所有工单一次性投递（减少走纸等待）
      const buffers = []
      const texts = []
      const itemsSnapshot = []
      let itemCount = 0
      const rowIds = []

      for (const [type, rows] of sections.entries()) {
        const items = rows.map((r) => ({
          dish_name: r.dish_name,
          // 加菜用**有效数量**：加菜行也可能被部分退掉，厨房应只做剩下的份数
          qty:
            type === CHANGE_TYPE.NORMAL
              ? Number(r.qty || 0)
              : type === CHANGE_TYPE.ADD
                ? Number(r.effective_qty ?? r.change_qty ?? r.qty ?? 0)
                : Number(r.change_qty || r.qty || 0),
          remark: r.remark,
          price_cent: r.price_cent
        }))
        const data = {
          shopName: config.app.shopName,
          order: detail.order,
          printerName,
          section: { type, items },
          cols,
          printTime,
          // 菜品备注是否上厨房单（有些店觉得备注干扰厨师看数量）
          printRemark: config.kitchen?.printRemark !== false
        }
        buffers.push(buildKitchenBuffer(data, { cutMode: printer?.cut_mode ?? 0 }))
        texts.push(renderKitchenText(data))
        itemsSnapshot.push({ type, items })
        itemCount += items.reduce((n, i) => n + (Number(i.qty) || 0), 0)
        for (const r of rows) rowIds.push(r.id)
      }

      const content = texts.join(PRINTER_SEP)
      const buffer = Buffer.concat(buffers.flatMap((b, i) => (i === 0 ? [b] : [Buffer.from('\n'), b])))
      const typesText = sections.size === 1 ? TICKET_TYPE_TEXT[[...sections.keys()][0]] : '厨房单(多类)'

      const result = await dispatch({
        printerName,
        buffer,
        content,
        kind: 'kitchen',
        label: typesText,
        paperCols: cols
      })

      // 工单落库：无论成功失败都留痕，"未打出"的单要能被看见并补打
      const ticketId = db.tx(() => {
        const { id } = store.insert('print_ticket', {
          order_id: detail.order.id,
          ticket_no: nextTicketNo(),
          ticket_type: sections.size === 1 ? [...sections.keys()][0] : CHANGE_TYPE.NORMAL,
          printer_id: printer?.id ?? null,
          printer_name: printerName,
          paper_cols: cols,
          item_count: itemCount,
          items_json: JSON.stringify(itemsSnapshot),
          content,
          print_mode: printMode,
          status: result.printed ? 'SUCCESS' : 'FAIL',
          err_msg: result.printed ? null : result.message,
          operator_id: payload.operatorId ?? null,
          created_at: printTime
        })
        // 归属回写分两层（首单行与变更行同规则）：
        //   · printed_qty / printed_ticket_id —— 记录"已派发过工单"。
        //     即使投递失败也写，否则每次点按钮都会把同一批内容重新出单。
        //   · change_printed —— 只有**真正投递成功**才置位，
        //     它是"这道菜确实送到厨房了"的唯一判据，绝不能因失败而置位。
        for (const rowId of rowIds) {
          const row = db.get('SELECT change_type, qty FROM order_item WHERE id = ?', [rowId])
          if (!row) continue
          if (row.change_type === CHANGE_TYPE.NORMAL) {
            // 首单行的 printed_qty 记录"这份已出过单"，不做累加
            db.run('UPDATE order_item SET printed_qty = ? WHERE id = ?', [Number(row.qty || 0), rowId])
          } else if (result.printed) {
            db.run('UPDATE order_item SET change_printed = 1, printed_ticket_id = ? WHERE id = ?', [id, rowId])
          } else {
            db.run('UPDATE order_item SET printed_ticket_id = ? WHERE id = ?', [id, rowId])
          }
        }
        return id
      })

      recordPrint({
        order_id: detail.order.id,
        job_type: 'kitchen',
        printer_id: printer?.id ?? null,
        printer_name: printerName,
        paper_cols: cols,
        item_count: itemCount,
        status: result.printed ? 'SUCCESS' : 'FAIL',
        err_msg: result.printed ? null : result.message,
        operator_id: payload.operatorId ?? null
      })

      tickets.push({
        id: ticketId,
        ticketNo: db.get('SELECT ticket_no FROM print_ticket WHERE id = ?', [ticketId])?.ticket_no,
        label: typesText,
        printerName,
        sections: itemsSnapshot,
        itemCount,
        printed: result.printed,
        simulated: result.simulated,
        filePath: result.filePath,
        binPath: result.binPath,
        fallback: result.fallback,
        content,
        message: result.message
      })
      if (result.printed) anyPrinted = true
    }

    const failed = tickets.filter((t) => !t.printed).length
    logger.info(
      `厨房出单：${detail.order.order_no} ${tickets.length} 张（${tickets
        .map((t) => t.label)
        .join('/')}）${anyPrinted ? '' : '，未实际投递'}` + (failed ? `，${failed} 张待补打` : '')
    )

    return {
      kind: 'kitchen',
      printed: anyPrinted,
      skipped: false,
      tickets,
      failed,
      orderId: detail.order.id,
      orderNo: detail.order.order_no,
      message: failed
        ? `有 ${failed} 张未打出，已改用系统打印；若仍未出纸请用补打`
        : '已送厨房'
    }
  }

  /**
   * 补打指定工单：完全不动业务数据，只重新投递一次并记日志。
   * @param {{ ticketId:number, operatorId?:number }} payload
   */
  async function reprintTicket(payload = {}) {
    const ticket = repos.tickets.getById(payload.ticketId)
    if (!ticket) throw notFound('工单不存在')
    const printer = ticket.printer_id ? store.getById('printer', ticket.printer_id) : null
    const printerName = printer?.name || ticket.printer_name || ''
    const cols = printer?.paper_cols || ticket.paper_cols || config.kitchen.paperCols || 32

    // 用快照重排，保证补打内容与当初出单完全一致（哪怕菜品后来改了价）
    const snapshot = JSON.parse(ticket.items_json || '[]')
    const order = store.getById('order', ticket.order_id)
    const printTime = formatDateTime()
    const buffers = []
    const texts = []
    for (const section of snapshot) {
      const data = {
        shopName: config.app.shopName,
        order,
        printerName,
        section,
        cols,
        printTime,
        // 补打沿用当前设置（工单已存 items_json，备注内容还在，只是决定要不要印）
        printRemark: config.kitchen?.printRemark !== false
      }
      buffers.push(buildKitchenBuffer(data, { cutMode: printer?.cut_mode ?? 0 }))
      texts.push(renderKitchenText(data))
    }
    const content = texts.length ? texts.join(PRINTER_SEP) : ticket.content
    const buffer = Buffer.concat(buffers.flatMap((b, i) => (i === 0 ? [b] : [Buffer.from('\n'), b])))

    const result = await dispatch({
      printerName,
      buffer,
      content,
      kind: 'kitchen-reprint',
      label: TICKET_TYPE_TEXT[ticket.ticket_type] || ticket.ticket_type,
      paperCols: cols
    })

    recordPrint({
      order_id: ticket.order_id,
      job_type: 'kitchen',
      printer_id: ticket.printer_id ?? null,
      printer_name: printerName,
      paper_cols: cols,
      item_count: ticket.item_count,
      status: result.printed ? 'SUCCESS' : 'FAIL',
      err_msg: result.printed ? null : `补打工单 ${ticket.ticket_no}：${result.message}`,
      operator_id: payload.operatorId ?? null
    })

    logger.info(
      `补打工单 ${ticket.ticket_no}（${TICKET_TYPE_TEXT[ticket.ticket_type] || ticket.ticket_type}）` +
        `${result.printed ? '成功' : '未投递，回退系统打印'}`
    )

    return {
      kind: 'kitchen-reprint',
      ticketId: ticket.id,
      ticketNo: ticket.ticket_no,
      label: TICKET_TYPE_TEXT[ticket.ticket_type] || ticket.ticket_type,
      printerName,
      printed: result.printed,
      simulated: result.simulated,
      filePath: result.filePath,
      binPath: result.binPath,
      fallback: result.fallback,
      content,
      message: result.printed ? `已补打 ${ticket.ticket_no}` : result.message
    }
  }

  /** 厨房工单列表（补打面板 + "有单没打出去"提醒） */
  function listTickets({ orderId, limit = 100 } = {}) {
    if (!orderId) throw badRequest('缺少订单号')
    const rows = repos.tickets.listByOrder(orderId, limit)
    return {
      rows: rows.map((t) => ({
        ...t,
        label: TICKET_TYPE_TEXT[t.ticket_type] || t.ticket_type,
        items: JSON.parse(t.items_json || '[]'),
        needReprint: t.status !== 'SUCCESS'
      })),
      failed: repos.tickets.countFailed(orderId)
    }
  }

  return {
    listSystemPrinters,
    /** 模拟打印开关与输出目录（界面用） */
    simulateStatus: () => ({
      simulate: simulateOn(),
      dir: simulateDirPath(),
      desktop: desktopDir(),
      /** 统一输出目录（诊断/备份/模拟打印都往这里放） */
      outputDir: resolveOutputDir({ outputDir: config.app?.outputDir, ensure: true }),
      configuredDir: config.printer?.simulateDir || ''
    }),
    testPrint: async ({ printerName, paperCols } = {}) => {
      const cols = Number(paperCols) || config.receipt.paperCols || 32
      const name = printerName || ''
      const buffer = buildTestPage({ printerName: name || '(未指定)', paperCols: cols })
      // 模拟模式下测试页同样写文件，这样不接打印机也能验证纸宽与中文
      if (simulateOn()) {
        const res = await dispatch({
          printerName: name,
          buffer,
          content: renderTestPageText({ printerName: name, paperCols: cols }),
          kind: 'test',
          label: `${cols}列`,
          paperCols: cols
        })
        logger.info(`测试页已模拟写出: ${res.filePath}`)
        return res
      }
      const res = await printRaw(name, buffer)
      logger.info(`测试页已发送: ${name} (${res.bytes} 字节, ${res.costMs}ms)`)
      return res
    },
    openCashDrawer: async ({ printerName, pin = 0 } = {}) => {
      if (simulateOn()) {
        logger.info('模拟模式：钱箱指令未真实发送')
        return { simulated: true, message: '模拟模式：钱箱指令未真实发送' }
      }
      const name = printerName || ''
      const res = await openCashDrawer(name, pin)
      logger.info(`钱箱指令已发送: ${name}`)
      return res
    },
    printReceipt,
    printOrderSlip,
    printKitchenTickets,
    reprintTicket,
    listTickets,
    simulateDirPath,
    buildTestPage
  }
}

/** 模拟模式下测试页的可读文本 */
function renderTestPageText({ printerName, paperCols }) {
  return [
    '打印测试页',
    '—— yupos 收银系统 ——',
    '================================',
    `打印机   : ${printerName || '(未指定)'}`,
    `纸张列数 : ${paperCols} 列`,
    `对齐测试 : 汉字与数字混排 12.00 元`,
    '--------------------------------',
    '蒜蓉小龙虾（大份）      2   168.00',
    '冰镇啤酒                6    36.00',
    '================================',
    '★ 若以上内容清晰、无乱码即配置成功 ★'
  ].join('\n')
}

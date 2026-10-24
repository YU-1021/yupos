/**
 * 打印服务。
 *
 * 两类输出：
 *   1. 顾客小票（整合版）—— 结算后打印，只体现有效数量与最终金额
 *   2. 厨房小票（分单）  —— 原始单 / 加菜单 / 退菜单，按打印机分组各出一张，且不含价格
 *
 * 投递方式：ESC/POS 字节 → Windows RAW（winspool）。
 * 若 RAW 投递失败（打印机离线、未配置等），返回 content 让渲染层走系统打印兜底，
 * 并且**不**更新打印留痕，保证重试时不会漏打。
 */

import { printRaw, openCashDrawer, listSystemPrinters } from './raw.windows.js'
import { buildReceiptBuffer, renderReceiptText } from './templates/receipt.js'
import { buildKitchenBuffer, renderKitchenText } from './templates/kitchen.js'
import { badRequest, notFound } from '../util/errors.js'
import { formatDateTime } from '../util/time.js'
import { encodingAvailable, DEFAULT_ENCODING } from './encoding.js'
import { createBuilder, ALIGN, money } from './escpos.js'
import { CHANGE_TYPE } from '../util/order-items.js'

export function createPrintService(ctx) {
  const { logger, config, repos, store, db, emit } = ctx

  /** 取订单 + 明细（含 effective_qty / effective_amount_cent） */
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
  async function deliver({ printerName, buffer, content, job }) {
    if (!printerName) {
      return {
        printed: false,
        fallback: true,
        content,
        message: '未配置打印机，已改用系统打印对话框'
      }
    }
    try {
      const res = await printRaw(printerName, buffer)
      logger.info(`打印成功 [${job.type}] → ${printerName} (${res.bytes} 字节, ${res.costMs}ms)`)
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

  // ───────────────────────── 顾客小票 ─────────────────────────

  /**
   * 顾客小票（整合版）。结算后调用；重打时标记 reprint。
   * @param {{ orderId:number, printerName?:string, operatorId?:number, reprint?:boolean }} payload
   */
  async function printReceipt(payload = {}) {
    const detail = loadOrder(payload.orderId)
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

    const result = await deliver({
      printerName,
      buffer,
      content,
      job: {
        orderId: detail.order.id,
        job_type: 'receipt',
        printer_id: printer?.id ?? null,
        printer_name: printerName,
        paper_cols: cols,
        item_count: detail.summary.qty_total,
        operator_id: payload.operatorId ?? null
      }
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

    return {
      ...result,
      kind: 'receipt',
      cols,
      totalCent: detail.summary.total_cent
    }
  }

  // ───────────────────────── 厨房小票 ─────────────────────────

  /**
   * 厨房小票（分单）。
   * @param {{ orderId:number, mode?:'pending'|'all', types?:string[], operatorId?:number }} payload
   *   mode='pending'（默认）只打还没出过单的：原始行未打部分 + 未打印的加菜/退菜
   *   mode='all'     强制重打全部（用于补打）
   */
  async function printKitchenTickets(payload = {}) {
    const detail = loadOrder(payload.orderId)
    const mode = payload.mode || 'pending'
    const types = payload.types || [CHANGE_TYPE.NORMAL, CHANGE_TYPE.ADD, CHANGE_TYPE.VOID]
    const printTime = formatDateTime()

    // 组单：未打的原始行 / 未打印的加菜 / 未打印的退菜
    const sections = []
    if (types.includes(CHANGE_TYPE.NORMAL) && detail.order.status !== 'CANCELLED') {
      const pending = detail.items.filter(
        (r) => r.change_type === CHANGE_TYPE.NORMAL && Number(r.printed_qty || 0) < Number(r.qty || 0)
      )
      if (pending.length) sections.push({ type: CHANGE_TYPE.NORMAL, rows: pending })
    }
    if (types.includes(CHANGE_TYPE.ADD)) {
      const pending = detail.items.filter((r) => r.change_type === CHANGE_TYPE.ADD && !r.change_printed)
      if (pending.length) sections.push({ type: CHANGE_TYPE.ADD, rows: pending })
    }
    if (types.includes(CHANGE_TYPE.VOID)) {
      const pending = detail.items.filter((r) => r.change_type === CHANGE_TYPE.VOID && !r.change_printed)
      if (pending.length) sections.push({ type: CHANGE_TYPE.VOID, rows: pending })
    }

    if (!sections.length) {
      return {
        kind: 'kitchen',
        printed: false,
        skipped: true,
        tickets: [],
        message: '没有需要送厨房的内容'
      }
    }

    // 按打印机分组：同一台机器出的内容合并到该打印机的一次投递里
    const PRINTER_SEP = '\n\n---------- 换纸 ----------\n\n'
    const byPrinter = new Map()
    for (const section of sections) {
      for (const row of section.rows) {
        // 临时菜品不进厨房单
        if (row.is_custom) continue
        const targets = repos.dishes.resolveKitchenPrinters({
          kitchen_printer_id: row.kitchen_printer_id,
          category_id: row.category_id
        })
        const list = targets.length ? targets : [null]
        for (const printer of list) {
          const key = printer?.id ?? 0
          if (!byPrinter.has(key)) {
            byPrinter.set(key, { printer, tickets: [] })
          }
          const bucket = byPrinter.get(key).tickets
          const existing = bucket.find((t) => t.type === section.type)
          const qty =
            section.type === CHANGE_TYPE.NORMAL
              ? Number(row.qty || 0)
              : Number(row.change_qty || row.qty || 0)
          if (existing) {
            existing.items.push({ dish_name: row.dish_name, qty, remark: row.remark })
          } else {
            bucket.push({
              type: section.type,
              items: [{ dish_name: row.dish_name, qty, remark: row.remark }]
            })
          }
        }
      }
    }

    const tickets = []
    let anyPrinted = false

    for (const { printer, tickets: ticketSections } of byPrinter.values()) {
      if (!ticketSections.length) continue
      const cols = printer?.paper_cols || config.kitchen.paperCols || 32
      const printerName = printer?.name || ''

      // 合并字节与文本
      const buffers = []
      const texts = []
      for (const section of ticketSections) {
        const data = {
          shopName: config.app.shopName,
          order: detail.order,
          printerName,
          section,
          cols,
          printTime
        }
        buffers.push(buildKitchenBuffer(data, { cutMode: printer?.cut_mode ?? 0 }))
        texts.push(renderKitchenText(data))
      }
      const content = texts.join(PRINTER_SEP)
      const buffer = Buffer.concat(
        buffers.flatMap((b, i) => (i === 0 ? [b] : [Buffer.from('\n'), b]))
      )

      const result = await deliver({
        printerName,
        buffer,
        content,
        job: {
          orderId: detail.order.id,
          job_type: 'kitchen',
          printer_id: printer?.id ?? null,
          printer_name: printerName
        }
      })

      const itemCount = ticketSections.reduce(
        (s, t) => s + t.items.reduce((n, i) => n + (Number(i.qty) || 0), 0),
        0
      )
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
        printerName,
        sections: ticketSections.map((t) => ({ type: t.type, items: t.items })),
        itemCount,
        printed: result.printed,
        fallback: result.fallback,
        content,
        message: result.message
      })
      if (result.printed) anyPrinted = true
    }

    // 只有真正打出去了才更新留痕，否则重试会漏打
    if (anyPrinted) {
      db.tx(() => {
        for (const section of sections) {
          for (const row of section.rows) {
            if (section.type === CHANGE_TYPE.NORMAL) {
              if (row.is_custom) continue
              db.run('UPDATE order_item SET printed_qty = ? WHERE id = ?', [Number(row.qty || 0), row.id])
            } else {
              db.run('UPDATE order_item SET change_printed = 1 WHERE id = ?', [row.id])
            }
          }
        }
      })
    }

    logger.info(
      `厨房分单完成：订单 ${detail.order.order_no}，${tickets.length} 台打印机，` +
        `${sections.map((s) => `${s.type}×${s.rows.length}`).join(' ')}` +
        (anyPrinted ? '' : '（未实际投递，已回退系统打印）')
    )

    return {
      kind: 'kitchen',
      printed: anyPrinted,
      skipped: false,
      tickets,
      orderId: detail.order.id,
      orderNo: detail.order.order_no,
      message: anyPrinted ? '已送厨房' : '未能直连打印机，已改用系统打印对话框'
    }
  }

  return {
    listSystemPrinters,
    testPrint: async ({ printerName, paperCols } = {}) => {
      const cols = Number(paperCols) || config.receipt.paperCols || 32
      const name = printerName || ''
      const buffer = buildTestPage({ printerName: name || '(未指定)', paperCols: cols })
      const res = await printRaw(name, buffer)
      logger.info(`测试页已发送: ${name} (${res.bytes} 字节, ${res.costMs}ms)`)
      return res
    },
    openCashDrawer: async ({ printerName, pin = 0 } = {}) => {
      const name = printerName || ''
      const res = await openCashDrawer(name, pin)
      logger.info(`钱箱指令已发送: ${name}`)
      return res
    },
    printReceipt,
    printKitchenTickets,
    buildTestPage
  }
}

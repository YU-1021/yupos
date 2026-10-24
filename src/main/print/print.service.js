/**
 * 打印服务（框架阶段）。
 *
 * 已完成：打印机列表、测试页、钱箱。
 * 待实现（P4 阶段）：顾客小票模板、厨房分单打印。
 * 两者会复用同一 escpos 构建器与 raw.windows 投递层，接口签名已冻结。
 */

import { createBuilder, ALIGN, money } from './escpos.js'
import { printRaw, openCashDrawer, listSystemPrinters } from './raw.windows.js'
import { notImplemented } from '../util/errors.js'
import { formatDateTime } from '../util/time.js'
import { encodingAvailable, DEFAULT_ENCODING } from './encoding.js'

export function createPrintService(ctx) {
  const { logger, config } = ctx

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

  return {
    /** 列出 Windows 系统打印机 */
    listSystemPrinters,

    /** 打印测试页 */
    async testPrint({ printerName, paperCols } = {}) {
      const cols = Number(paperCols) || config.receipt.paperCols || 32
      const name = printerName || ''
      const buf = buildTestPage({ printerName: name || '(未指定)', paperCols: cols })
      const res = await printRaw(name, buf)
      logger?.info(`测试页已发送: ${name} (${res.bytes} 字节, ${res.costMs}ms)`)
      return res
    },

    /** 弹钱箱 */
    async openCashDrawer({ printerName, pin = 0 } = {}) {
      const name = printerName || ''
      const res = await openCashDrawer(name, pin)
      logger?.info(`钱箱指令已发送: ${name}`)
      return res
    },

    /** 顾客小票（P4 实现） */
    async printReceipt() {
      throw notImplemented('顾客小票打印将在订单模块阶段实现')
    },

    /** 厨房分单打印（P4 实现） */
    async printKitchenTickets() {
      throw notImplemented('厨房分单打印将在订单模块阶段实现')
    },

    /** 供自检使用：构建好的测试页字节长度 */
    buildTestPage
  }
}

/**
 * 打印机域通道：配置、系统打印机列表、测试打印、分类映射。
 */

import { IPC } from './channels.js'
import { badRequest } from '../util/errors.js'

export function registerPrinterHandlers(handle, ctx) {
  const { repos, store, print } = ctx

  handle(IPC.PRINTER_LIST, () => ({ rows: repos.printers.listAll() }))

  handle(IPC.PRINTER_SYSTEM_LIST, () => print.listSystemPrinters())

  handle(IPC.PRINTER_SAVE, (payload = {}) => {
    const name = String(payload.name || '').trim()
    if (!name) throw badRequest('请选择或填写打印机名称')
    const res = repos.printers.save({ ...payload, name, is_default: payload.is_default ? 1 : 0 })
    return { id: res.id, row: store.getById('printer', res.id) }
  })

  handle(IPC.PRINTER_REMOVE, ({ id }) => repos.printers.remove(id))

  handle(IPC.PRINTER_TEST, ({ printerName, paperCols }) =>
    print.testPrint({ printerName, paperCols })
  )

  /** 模拟打印状态：开关 + 输出目录（界面用它显示"会落到哪个文件夹"） */
  handle(IPC.PRINTER_SIMULATE_STATUS, () => print.simulateStatus())

  /** 用资源管理器打开模拟打印目录，便于当场核对文件 */
  handle(IPC.PRINTER_OPEN_SIMULATE_DIR, async () => {
    const dir = print.simulateDirPath()
    const { shell } = await import('electron')
    const err = await shell.openPath(dir)
    return { dir, opened: !err, message: err || '已打开' }
  })

  /** 在资源管理器中定位某个文件（打印完成后"查看"用） */
  handle(IPC.PRINTER_REVEAL_PATH, async ({ target }) => {
    if (!target) throw badRequest('缺少要打开的文件路径')
    const { shell } = await import('electron')
    shell.showItemInFolder(target)
    return { target, opened: true }
  })

  handle(IPC.PRINTER_OPEN_CASH_DRAWER, ({ printerName, pin = 0 }) =>
    print.openCashDrawer({ printerName, pin })
  )

  handle(IPC.CATEGORY_PRINTER_LIST, () => ({ rows: repos.printers.categoryMap() }))

  handle(IPC.CATEGORY_PRINTER_SAVE, ({ categoryId, printerIds = [] }) => {
    if (!categoryId) throw badRequest('请选择分类')
    return repos.printers.saveCategoryMap(Number(categoryId), printerIds.map(Number))
  })
}

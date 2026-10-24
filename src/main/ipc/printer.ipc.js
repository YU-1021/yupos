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

  handle(IPC.PRINTER_OPEN_CASH_DRAWER, ({ printerName, pin = 0 }) =>
    print.openCashDrawer({ printerName, pin })
  )

  handle(IPC.CATEGORY_PRINTER_LIST, () => ({ rows: repos.printers.categoryMap() }))

  handle(IPC.CATEGORY_PRINTER_SAVE, ({ categoryId, printerIds = [] }) => {
    if (!categoryId) throw badRequest('请选择分类')
    return repos.printers.saveCategoryMap(Number(categoryId), printerIds.map(Number))
  })
}

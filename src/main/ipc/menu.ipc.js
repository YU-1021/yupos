/**
 * 菜单域通道：菜品分类与菜品的增删改查。
 */

import { IPC } from './channels.js'
import { badRequest } from '../util/errors.js'

export function registerMenuHandlers(handle, ctx) {
  const { repos, store } = ctx

  // ───────────── 分类 ─────────────
  handle(IPC.CATEGORY_LIST, (query = {}) => {
    const rows = query.withCount === false ? repos.categories.listAll(query) : repos.categories.listWithCount()
    return { rows }
  })

  handle(IPC.CATEGORY_SAVE, (payload = {}) => {
    const name = String(payload.name || '').trim()
    if (!name) throw badRequest('分类名称不能为空')
    const res = store.save('category', { ...payload, name })
    return { id: res.id, row: store.getById('category', res.id) }
  })

  handle(IPC.CATEGORY_REMOVE, ({ id }) => repos.categories.removeCascade(id))

  // ───────────── 菜品 ─────────────
  handle(IPC.DISH_LIST, (query = {}) => ({
    rows: repos.dishes.listByCategory(query.categoryId, { onlyEnabled: !!query.onlyEnabled })
  }))

  handle(IPC.DISH_GET, ({ id }) => {
    const row = store.getById('dish', id)
    if (!row) throw badRequest('菜品不存在')
    return { row, printers: repos.dishes.resolveKitchenPrinters(row) }
  })

  handle(IPC.DISH_SAVE, (payload = {}) => {
    const name = String(payload.name || '').trim()
    if (!name) throw badRequest('菜品名称不能为空')
    if (payload.price_cent === undefined || payload.price_cent === null || payload.price_cent === '') {
      throw badRequest('请填写菜品价格')
    }
    const res = store.save('dish', { ...payload, name })
    return { id: res.id, row: store.getById('dish', res.id) }
  })

  handle(IPC.DISH_REMOVE, ({ id }) => repos.dishes.remove(id))

  handle(IPC.DISH_LOOKUP_CODE, ({ code }) => {
    const row = repos.dishes.lookupByCode(code)
    return { row }
  })
}

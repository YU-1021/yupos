/**
 * Electron 内端到端自检。
 *
 * 与 scripts/smoke.mjs 的区别：
 *   smoke.mjs 直接调用业务模块（纯 Node）；
 *   本自检走**真实的 IPC 通道处理器**，用于验证
 *   main → IPC 注册 → 仓储 → SQLite → 支付编排 整条链路。
 *
 * 触发方式：启动时带 YUPOS_SELFTEST=1，例如
 *   set YUPOS_SELFTEST=1 && npx electron .
 * 自检结束后自动退出，结果同时打印到控制台与写入 selftest-report.json。
 */

import fs from 'node:fs'
import path from 'node:path'
import { IPC, ORDER_STATUS } from '@shared/ipc-contract.mjs'

export async function runSelfTest(ctx, { outDir, timeoutMs = 120000 } = {}) {
  const results = []
  let passed = 0
  let failed = 0

  /**
   * 看门狗：自检若卡在某个 await（网络、打印机枚举等）上，
   * app.exit 将永远执行不到，进程会驻留 —— 这在无人值守的
   * 打包验收里会造成"文件被占用、后续打包 EPERM"的连锁问题。
   */
  const watchdog = setTimeout(() => {
    ctx.logger.error(`[selftest] 超过 ${timeoutMs}ms 未完成，强制退出`)
    console.log(`SELFTEST_TIMEOUT ${timeoutMs}ms`)
    ctx.dispose?.()
    process.exit(2)
  }, timeoutMs)
  watchdog.unref?.()

  const check = (name, ok, extra = '') => {
    if (ok) passed++
    else failed++
    results.push({ name, ok: !!ok, extra: String(extra || '') })
    ctx.logger.info(`[selftest] ${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ` | ${extra}` : ''}`)
  }

  /** 调用 IPC 通道并解包 { ok, data } 契约 */
  const call = async (channel, payload) => {
    const res = await ctx.ipc.invoke(channel, payload)
    if (!res?.ok) {
      const err = new Error(`[${res?.error?.code}] ${res?.error?.message}`)
      err.code = res?.error?.code
      throw err
    }
    return res.data
  }

  try {
    const channels = ctx.ipc.channels()
    check('IPC 通道已注册', channels.length >= 30, `count=${channels.length}`)

    // 0) 打包形态下的资源定位：配置/证书/图标必须能从 extraResources 找到，
    //    否则会出现"打包后门店配置与图标静默失效"这类最难查的问题
    const { describePaths } = await import('./resolve.js')
    const found = describePaths()
    check('可定位配置目录', !!found.configDir, `configDir=${found.configDir}`)
    check('可定位应用图标', !!found.icon, `icon=${found.icon}`)
    check('可定位预加载脚本', !!found.preload, `preload=${found.preload}`)
    check('可定位渲染页面', !!found.rendererIndex, `renderer=${found.rendererIndex}`)

    // 1) 健康自检
    const health = await call(IPC.APP_HEALTH)
    check('健康检查通过', health.ok === true, JSON.stringify(health.problems || []))
    check('SQLite 驱动为 node:sqlite', health.database?.driver === 'node:sqlite')
    check('WAL 模式已启用', health.database?.journal === 'wal', health.database?.journal)
    check('外键约束已启用', health.database?.foreignKeys === true)
    check('迁移已应用', health.migrations?.current === 1, `v${health.migrations?.current}`)

    // 2) 应用信息
    const info = await call(IPC.APP_INFO)
    check('应用信息含本机 IP', !!info.net?.localIPv4, info.net?.localIPv4)
    check('支付可用性已暴露', !!info.pay, JSON.stringify(info.pay))
    check('中文字票编码可用', info.printerEncoding?.available === true)

    // 3) 会话与操作员
    const operators = await call(IPC.OPERATOR_LIST)
    check('存在默认操作员', operators.length >= 1, `count=${operators.length}`)
    const operatorId = operators[0].id
    const session = await call(IPC.SESSION_SET_OPERATOR, { operatorId })
    check('可设置当前操作员', session.operator?.id === operatorId, JSON.stringify(session.operator))

    // 4) 菜品分类与菜品
    const cats = await call(IPC.CATEGORY_LIST, { withCount: true })
    check('默认分类已写入', cats.rows.length >= 4, `count=${cats.rows.length}`)
    const categoryId = cats.rows[0].id

    const stamp = Date.now().toString().slice(-6)
    const dish = await call(IPC.DISH_SAVE, {
      category_id: categoryId,
      name: `自检菜品${stamp}`,
      code: `zc${stamp}`,
      price_cent: 2800,
      print_kitchen: 1
    })
    check('新增菜品成功', dish.id > 0, `id=${dish.id}`)

    const secondDish = await call(IPC.DISH_SAVE, {
      category_id: categoryId,
      name: `自检菜品B${stamp}`,
      price_cent: 1500,
      print_kitchen: 1
    })
    check('新增第二个菜品成功', secondDish.id > 0, `id=${secondDish.id}`)

    const looked = await call(IPC.DISH_LOOKUP_CODE, { code: `zc${stamp}` })
    check('助记码可查回菜品', looked.row?.id === dish.id)

    const dishes = await call(IPC.DISH_LIST, {})
    check('菜品列表可读', dishes.rows.length >= 1, `count=${dishes.rows.length}`)

    // 5) 打印机配置（不触发真实打印）
    const sysPrinters = await ctx.print.listSystemPrinters().catch((err) => ({ error: err.message }))
    check(
      '可枚举系统打印机',
      Array.isArray(sysPrinters),
      Array.isArray(sysPrinters) ? `count=${sysPrinters.length}` : sysPrinters.error
    )

    const printer = await call(IPC.PRINTER_SAVE, {
      name: `自检厨房机${stamp}`,
      usage: 'kitchen',
      paper_cols: 32,
      is_default: 0
    })
    check('可保存打印机配置', printer.id > 0, `id=${printer.id}`)
    await call(IPC.CATEGORY_PRINTER_SAVE, { categoryId, printerIds: [printer.id] })
    const map = await call(IPC.CATEGORY_PRINTER_LIST)
    check('分类打印映射可保存', map.rows.some((m) => m.category_id === categoryId && m.printer_id === printer.id))

    // 6) 建单
    const created = await call(IPC.ORDER_CREATE, {
      tableNo: '1',
      peopleCount: 2,
      items: [{ dishId: dish.id, qty: 2, remark: '少辣' }]
    })
    const orderId = created.order.id
    check('建单成功', orderId > 0, created.order.order_no)
    check('金额服务端重算正确', created.order.total_cent === 2800 * 2, `total=${created.order.total_cent}`)
    check('明细保留备注', created.items[0].remark === '少辣')
    check('订单初始为待支付', created.order.status === ORDER_STATUS.PENDING)
    check('桌号按数字保存', created.order.table_no === '1', created.order.table_no)

    const list = await call(IPC.ORDER_LIST, { dateFrom: '2000-01-01', dateTo: '2100-01-01', status: 'ALL' })
    check('订单列表可按日期查询', list.rows.some((r) => r.id === orderId), `total=${list.total}`)

    // 6b) 点单工作台：桌号规则、挂单列表、改单、加菜、删菜
    let tableGuard = null
    try {
      await call(IPC.ORDER_CREATE, { tableNo: 'A3', items: [{ dishId: dish.id, qty: 1 }] })
    } catch (err) {
      tableGuard = err
    }
    check('非数字桌号被拒绝', tableGuard?.code === 'BAD_REQUEST', tableGuard?.message)

    const packOrder = await call(IPC.ORDER_CREATE, { tableNo: null, items: [{ dishId: dish.id, qty: 1 }] })
    check('桌号可留空（打包带走）', packOrder.order.table_no === null, String(packOrder.order.table_no))

    const openList = await call(IPC.ORDER_OPEN_LIST, {})
    check('挂单列表可读取', openList.total >= 2, `total=${openList.total}`)
    const openRow = openList.rows.find((r) => r.id === orderId)
    check('挂单列表带菜品摘要', String(openRow?.items_summary || '').includes('×2'), openRow?.items_summary)
    check(
      '挂单按桌号升序、打包排最后',
      openList.rows[0].table_no === '1' && openList.rows[openList.rows.length - 1].table_no === null,
      JSON.stringify(openList.rows.map((r) => r.table_no))
    )

    const renamed = await call(IPC.ORDER_UPDATE, { id: orderId, tableNo: '8', peopleCount: 3 })
    check('改桌号/人数生效', renamed.order.table_no === '8' && renamed.order.people_count === 3)

    // 同菜品同备注 → 合并数量；备注不同 → 视为不同做法，必须各占一行
    const added = await call(IPC.ORDER_ADD_ITEMS, {
      orderId,
      items: [{ dishId: dish.id, qty: 1, remark: '少辣' }]
    })
    check('同菜品同备注合并到同一行', added.items.length === 1 && added.items[0].qty === 3, JSON.stringify(added.items.map((i) => i.qty)))
    check('加菜后金额重算正确', added.order.total_cent === 2800 * 3, `total=${added.order.total_cent}`)
    check('合并后明细 printed_qty=0（厨房只打增量）', added.items.every((i) => i.printed_qty === 0))

    const diffRemark = await call(IPC.ORDER_ADD_ITEMS, {
      orderId,
      items: [{ dishId: dish.id, qty: 1, remark: '免葱' }]
    })
    check(
      '备注不同的同菜品不合并（各占一行）',
      diffRemark.items.length === 2 && diffRemark.items.some((i) => i.remark === '免葱'),
      JSON.stringify(diffRemark.items.map((i) => i.remark))
    )

    // 换成第二个菜品，才能既验证"删一个"又验证"不能删空"
    await call(IPC.ORDER_ADD_ITEMS, { orderId, items: [{ dishId: secondDish.id, qty: 1 }] })
    const threeItems = await call(IPC.ORDER_DETAIL, { id: orderId })
    const targetItem = threeItems.items.find((i) => i.dish_id === secondDish.id)
    const afterRemove = await call(IPC.ORDER_REMOVE_ITEM, { orderId, itemId: targetItem.id })
    check('可删除单个菜品', afterRemove.items.length === 2, `left=${afterRemove.items.length}`)
    check(
      '删菜后金额重算正确',
      afterRemove.order.total_cent === afterRemove.items.reduce((s, i) => s + i.amount_cent, 0),
      `total=${afterRemove.order.total_cent}`
    )

    let emptyGuard = null
    try {
      // 删到只剩一行时再删，应被拒绝，避免出现 0 菜品订单
      const last = afterRemove.items[0]
      await call(IPC.ORDER_REMOVE_ITEM, { orderId, itemId: afterRemove.items[1].id })
      await call(IPC.ORDER_REMOVE_ITEM, { orderId, itemId: last.id })
    } catch (err) {
      emptyGuard = err
    }
    check('不允许把订单删空', emptyGuard?.code === 'BAD_REQUEST', emptyGuard?.message)
    check('删空失败后明细未被误删', (await call(IPC.ORDER_DETAIL, { id: orderId })).items.length === 1)

    // 7) 静态码出码 + 人工确认
    const qr = await call(IPC.PAY_CREATE, { orderId, method: 'WX_STATIC_MANUAL' })
    check('静态码出码成功', String(qr.codeUrl || '').startsWith('weixin://'), qr.codeUrl)
    const transactionId = qr.transaction.id

    let manualGuard = null
    try {
      await call(IPC.PAY_CONFIRM_MANUAL, { transactionId, operatorId: null })
    } catch (err) {
      manualGuard = err
    }
    check('人工确认强制要求操作员', manualGuard?.code === 'PAY_STATE_ERROR', manualGuard?.code || manualGuard?.message)

    const confirmed = await call(IPC.PAY_CONFIRM_MANUAL, { transactionId, operatorId })
    check('人工确认后订单已支付', confirmed.order.status === ORDER_STATUS.PAID)
    check('支付方式为静态码-人工确认', confirmed.order.pay_method === 'WX_STATIC_MANUAL')
    check('确认人被记录', confirmed.order.confirmed_by === operatorId)

    const payStatus = await call(IPC.PAY_STATUS, { orderId })
    check('收款状态可汇总', payStatus.payments.length >= 1 && !!payStatus.statusText, payStatus.statusText)

    const payLogs = await call(IPC.PAY_LOG_LIST, { limit: 20 })
    check('微信请求已留痕', payLogs.length >= 1, `count=${payLogs.length}`)

    // 8) 付款码链路（mock）
    const created2 = await call(IPC.ORDER_CREATE, { tableNo: '2', items: [{ dishId: dish.id, qty: 1 }] })
    const micro = await call(IPC.PAY_MICROPAY, {
      orderId: created2.order.id,
      authCode: '120061098828009401'
    })
    check('付款码 USERPAYING 返回等待并带轮询参数', micro.result === 'waiting' && micro.poll.timeoutMs === 45000, JSON.stringify(micro.poll || {}))

    const notEnough = await call(IPC.ORDER_CREATE, { tableNo: '3', items: [{ dishId: dish.id, qty: 1 }] })
    const microFail = await call(IPC.PAY_MICROPAY, {
      orderId: notEnough.order.id,
      authCode: '120061098828009403'
    })
    check('余额不足给出明确失败文案', microFail.result === 'fail' && microFail.errCode === 'NOTENOUGH', microFail.message)

    // 9) 打印与厨房单处于未实现阶段时，必须明确报错而不是静默成功
    let printGuard = null
    try {
      await call(IPC.PRINT_RECEIPT, { orderId })
    } catch (err) {
      printGuard = err
    }
    check('小票打印未实现时明确报错', printGuard?.code === 'NOT_IMPLEMENTED', printGuard?.message)

    // 加菜功能已实现，此处改为校验空明细被拒绝
    let addGuard = null
    try {
      await call(IPC.ORDER_ADD_ITEMS, { orderId: packOrder.order.id, items: [] })
    } catch (err) {
      addGuard = err
    }
    check('加菜必须提供明细', addGuard?.code === 'BAD_REQUEST', addGuard?.message)

    // 10) 作废（新建一单避免相互影响）
    const toCancel = await call(IPC.ORDER_CREATE, { tableNo: '4', items: [{ dishId: dish.id, qty: 1 }] })
    const cancelled = await call(IPC.ORDER_CANCEL, {
      id: toCancel.order.id,
      operatorId,
      reason: '自检作废'
    })
    check('作废成功并记录原因', cancelled.order.status === ORDER_STATUS.CANCELLED && cancelled.order.cancel_reason === '自检作废')

    let cancelNoReason = null
    try {
      await call(IPC.ORDER_CANCEL, { id: orderId, operatorId, reason: '' })
    } catch (err) {
      cancelNoReason = err
    }
    check('作废必须填写原因', !!cancelNoReason)

    // 11) 设置读写与密钥不回显
    await call(IPC.SETTING_SET, { key: 'app.shopName', value: '自检门店' })
    const settings = await call(IPC.SETTING_ALL)
    check('设置可写入并回读', settings.config.app.shopName === '自检门店', settings.config.app.shopName)
    check('APIv2 密钥不回显', settings.config.pay.wxpay.apiKey === '' && 'hasApiKey' in settings.config.pay.wxpay)

    // 12) 营业汇总
    const summary = await call(IPC.ORDER_DAILY_SUMMARY, {})
    check('当日营业汇总可用', summary.totals.order_count >= 1, JSON.stringify(summary.totals))
  } catch (err) {
    failed++
    results.push({ name: '自检执行中断', ok: false, extra: err?.stack || err?.message })
    ctx.logger.error('[selftest] 执行中断:', err?.stack || err?.message)
  }

  const report = {
    at: new Date().toISOString(),
    electron: process.versions.electron,
    node: process.versions.node,
    sqlite: ctx.db.health(),
    channels: ctx.ipc.channels().length,
    passed,
    failed,
    results
  }

  const target = path.join(outDir || ctx.paths.userDataDir, 'selftest-report.json')
  try {
    fs.writeFileSync(target, JSON.stringify(report, null, 2), 'utf8')
  } catch (err) {
    ctx.logger.warn('自检报告写入失败:', err?.message)
  }

  console.log(`\nSELFTEST_RESULT ${JSON.stringify({ passed, failed, report: target })}`)
  for (const r of results) {
    console.log(`  ${r.ok ? 'PASS' : 'FAIL'}  ${r.name}${r.extra ? `  [${r.extra}]` : ''}`)
  }
  console.log(`SELFTEST_SUMMARY passed=${passed} failed=${failed}`)

  clearTimeout(watchdog)
  return report
}

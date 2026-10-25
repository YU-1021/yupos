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

    // 自检是**离线验收**：必须跑在模拟模式下，否则会去打真打印机、真微信接口。
    // 先把模拟输出目录指到自检数据目录内，避免自检往真实桌面写 txt；
    // 再做模式切换，顺带验证"模式能自动派生打印/支付开关"。
    const simDir = path.join(ctx.paths.userDataDir, 'simulate-print')
    await call(IPC.SETTING_SET, { key: 'printer.simulateDir', value: simDir })
    const devMode = await call(IPC.SETTING_SET_MODE, { mode: 'dev' })
    check(
      '自检运行在模拟模式（不碰真实设备与真实扣款）',
      devMode.mode === 'dev' && devMode.simulate === true && devMode.mock === true,
      JSON.stringify({ mode: devMode.mode, simulate: devMode.simulate, mock: devMode.mock })
    )
    check('自检的模拟打印输出在自检目录内', (await call(IPC.PRINTER_SIMULATE_STATUS)).dir.startsWith(simDir))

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
    check('迁移已应用', health.migrations?.current >= 2, `v${health.migrations?.current}`)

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

    // 同菜品同备注 → 追加独立加菜行（不合并进原始行，便于单独出加菜单）
    const added = await call(IPC.ORDER_ADD_ITEMS, {
      orderId,
      items: [{ dishId: dish.id, qty: 1, remark: '少辣' }]
    })
    check(
      '加菜追加独立行（不与原始行合并）',
      added.groups.normal.length === 1 && added.groups.added.length === 1,
      `normal=${added.groups.normal.length} added=${added.groups.added.length}`
    )
    check('加菜计入应收', added.summary.total_cent === 2800 * 3, `total=${added.summary.total_cent}`)
    check('加菜行标注未出单', !added.groups.added[0].printed_ticket_id)

    // 临时自定义菜品：置顶 + 不进厨房单
    const customAdded = await call(IPC.ORDER_ADD_ITEMS, {
      orderId,
      items: [{ isCustom: true, name: '老板特调', priceCent: 8888, qty: 1 }]
    })
    check('临时菜品排第一位', customAdded.items[0].dish_name === '老板特调' && customAdded.items[0].is_custom === 1)
    check('临时菜品不进厨房单', customAdded.items[0].print_kitchen === 0)
    check(
      '临时菜品计入应收',
      customAdded.summary.total_cent === 2800 * 3 + 8888,
      `total=${customAdded.summary.total_cent}`
    )

    // 加菜单（给顾客核对，无价格）：打过一次后不该重复打
    const addSlip = await call(IPC.PRINT_ORDER_SLIP, { orderId, slipType: 'ADD' })
    check(
      '加菜单只列加菜行（不含原始行）',
      (addSlip.items || []).length >= 1 && (addSlip.items || []).every((i) => i.is_addition === true),
      JSON.stringify(addSlip.items)
    )
    check('加菜单带上加菜的备注', (addSlip.content || '').includes('少辣'), addSlip.content)
    check('加菜单不含价格', !/￥|\d+\.\d{2}/.test((addSlip.content || '').replace(/[0-9]{4}-[0-9]{2}-[0-9]{2}/g, '')))
    const addSlipAgain = await call(IPC.PRINT_ORDER_SLIP, { orderId, slipType: 'ADD' })
    check(
      '同一批加菜不重复打加菜单',
      addSlipAgain.skipped === true && (addSlipAgain.items || []).length === 0,
      addSlipAgain.message
    )

    // 退菜：不物理删除原行，追加 VOID 留痕
    const targetNormal = customAdded.groups.normal[0]
    const voided = await call(IPC.ORDER_VOID_ITEM, {
      orderId,
      itemId: targetNormal.id,
      qty: 1,
      reason: '客人退菜'
    })
    const refAfterVoid = voided.items.find((r) => r.id === targetNormal.id)
    check('退菜不删除原行', !!refAfterVoid)
    check('原行有效数量扣减', refAfterVoid.effective_qty === 1, `eff=${refAfterVoid.effective_qty}`)
    check('退菜追加留痕行', voided.groups.voided.length === 1 && voided.groups.voided[0].change_qty === 1)
    check(
      '退菜后应收扣减',
      voided.summary.total_cent === 2800 * 2 + 8888,
      `total=${voided.summary.total_cent}`
    )
    check('退菜记录操作员', voided.groups.voided[0].changed_by === operatorId)

    // 越界退菜必须被拒绝
    let voidGuard = null
    try {
      await call(IPC.ORDER_VOID_ITEM, { orderId, itemId: targetNormal.id, qty: 99 })
    } catch (err) {
      voidGuard = err
    }
    check('退菜份数越界被拒绝', voidGuard?.code === 'BAD_REQUEST', voidGuard?.message)

    // 撤销退菜：数量恢复
    const unvoided = await call(IPC.ORDER_UNVOID_ITEM, {
      orderId,
      voidItemId: voided.groups.voided[0].id,
      operatorId
    })
    check('撤销退菜后数量恢复', unvoided.items.find((r) => r.id === targetNormal.id).effective_qty === 2)
    check('撤销退菜后应收恢复', unvoided.summary.total_cent === 2800 * 3 + 8888)

    // 挂单列表金额也按有效数量，并带加菜/退菜标记
    const openRowChg = (await call(IPC.ORDER_OPEN_LIST, {})).rows.find((r) => r.id === orderId)
    check('挂单金额按有效数量', openRowChg.total_cent === unvoided.summary.total_cent, `${openRowChg.total_cent}`)
    check('挂单带加菜标记', openRowChg.add_count >= 1, `add=${openRowChg.add_count}`)

    // 8) 厨房出单与补打（未配置打印机 → 回退文本，同时验证工单留痕与幂等）
    // 下面几条验证的是"打印失败"的处理路径（工单标 FAIL、补打兜底、小票兜底）。
    // 模拟模式下不会失败（写文件必然成功），所以本节临时切回生产模式触发真实投递失败，
    // 用完立刻切回模拟模式。
    await call(IPC.SETTING_SET_MODE, { mode: 'prod' })
    check('本节切到生产模式以触发真实打印失败路径', (await call(IPC.SETTING_MODE)).mode === 'prod')
    const kitchen = await call(IPC.PRINT_KITCHEN, { orderId })
    check('厨房出单产出工单', Array.isArray(kitchen.tickets) && kitchen.tickets.length >= 1, `tickets=${kitchen.tickets?.length}`)
    check('厨房单不含价格', !/￥/.test((kitchen.tickets || []).map((t) => t.content).join('\n')))
    check('厨房单不含临时菜品', !JSON.stringify(kitchen.tickets || []).includes('老板特调'))
    check('工单带编号便于补打', (kitchen.tickets || []).every((t) => /^K\d{8}\d{4}$/.test(t.ticketNo || '')))

    // 关键：再点一次"出厨房单"不应重复出单（早期实现会重复打）
    const kitchenAgain = await call(IPC.PRINT_KITCHEN, { orderId })
    check(
      '重复出单被跳过（补打需按工单）',
      kitchenAgain.skipped === true && kitchenAgain.tickets.length === 0,
      kitchenAgain.message
    )

    const ticketList = await call(IPC.PRINT_TICKET_LIST, { orderId })
    check('工单列表可读取', ticketList.rows.length >= 1, `rows=${ticketList.rows.length}`)
    check('未打出的工单被标出', ticketList.failed >= 1, `failed=${ticketList.failed}`)
    check(
      '工单带菜名快照（补打内容与当初一致）',
      ticketList.rows.every((t) => Array.isArray(t.items) && t.items.length > 0)
    )

    // 补打：不改动任何业务数据（这是本次修掉的核心问题）
    const beforeReprint = await call(IPC.ORDER_DETAIL, { id: orderId })
    const targetTicket = ticketList.rows[0]
    const reprint = await call(IPC.PRINT_TICKET_REPRINT, { ticketId: targetTicket.id, operatorId })
    check('补打返回原工单内容', reprint.ticketNo === targetTicket.ticket_no && !!reprint.content)
    check('补打走系统打印兜底', reprint.fallback === true)
    const afterReprint = await call(IPC.ORDER_DETAIL, { id: orderId })
    check(
      '补打不改动已出单归属',
      JSON.stringify(afterReprint.groups.added.map((r) => r.printed_ticket_id)) ===
        JSON.stringify(beforeReprint.groups.added.map((r) => r.printed_ticket_id))
    )
    check(
      '补打不改动原始行已打数量',
      JSON.stringify(afterReprint.groups.normal.map((r) => r.printed_qty)) ===
        JSON.stringify(beforeReprint.groups.normal.map((r) => r.printed_qty))
    )

    // 待支付单打的是「出菜单」（不含价格）；顾客小票只在结算后打。
    const slip = await call(IPC.PRINT_ORDER_SLIP, { orderId, slipType: 'ORDER' })
    check('出菜单回退时带可打印文本', slip.fallback === true && typeof slip.content === 'string')
    check('出菜单不含任何价格', !/￥|\d+\.\d{2}/.test((slip.content || '').replace(/[0-9]{4}-[0-9]{2}-[0-9]{2}/g, '')), slip.content)
    check('出菜单含桌号与单号', (slip.content || '').includes('号桌') && (slip.content || '').includes('Y2026'))

    // 顾客小票必须结算后才能打（这是业务硬约定，不是技术限制）
    let receiptGuard = null
    try {
      await call(IPC.PRINT_RECEIPT, { orderId })
    } catch (err) {
      receiptGuard = err
    }
    check(
      '未结算拒绝打顾客小票',
      receiptGuard?.code === 'BAD_REQUEST' && String(receiptGuard.message).includes('结算'),
      receiptGuard?.message
    )

    // 顺手验证"未配置打印机 → 回退系统打印"的语义（同样是待支付单 → 用出菜单）
    const fallbackSlip = await call(IPC.PRINT_ORDER_SLIP, { orderId: packOrder.order.id, slipType: 'ORDER' })
    check(
      '未配置打印机时出菜单回退并带文本',
      fallbackSlip.fallback === true &&
        typeof fallbackSlip.content === 'string' &&
        fallbackSlip.content.length > 20,
      fallbackSlip.message
    )
    check(
      '回退时明确说明已改用系统打印',
      typeof fallbackSlip.message === 'string' && fallbackSlip.message.length > 0,
      fallbackSlip.message
    )
    // 打印失败路径验证完毕，切回模拟模式供后面的模拟打印断言使用
    await call(IPC.SETTING_SET_MODE, { mode: 'dev' })
    check('打印失败路径验证完毕，切回模拟模式', (await call(IPC.SETTING_MODE)).mode === 'dev')
    check(
      '出菜单为整单件数',
      typeof slip.itemCount === 'number' && slip.itemCount > 0,
      `items=${slip.itemCount}`
    )
    const printLogs = await call(IPC.PRINT_LOGS, { orderId })
    check('打印日志已落库', printLogs.length >= 2, `logs=${printLogs.length}`)

    // 8b) 模拟打印机：开启后走本地 txt 通道，不碰真实设备
    // 输出目录已在开头指向自检数据目录，这里只验证读写与开关
    await call(IPC.SETTING_SET, { key: 'printer.simulate', value: true })
    check('模拟打印配置可写入', ctx.config.printer?.simulate === true)
    const simStatus = await call(IPC.PRINTER_SIMULATE_STATUS)
    check('模拟打印状态可查', simStatus.simulate === true && !!simStatus.dir)
    check('模拟目录可自定义（自检不污染桌面）', String(simStatus.dir).startsWith(simDir), simStatus.dir)

    // 模拟通道用「出菜单」验证（待支付单；顾客小票要求已结算）
    const simSlip = await call(IPC.PRINT_ORDER_SLIP, { orderId, slipType: 'ORDER' })
    check('模拟打印被判定为已打印', simSlip.printed === true && simSlip.simulated === true)
    check('模拟打印给出 txt 路径', !!simSlip.filePath)
    const simExists = await import('node:fs').then((fs) => fs.existsSync(simSlip.filePath))
    check('模拟打印 txt 真实落盘', simExists === true, simSlip.filePath)
    if (simExists) {
      const fs = await import('node:fs')
      const txt = fs.readFileSync(simSlip.filePath, 'utf8')
      check('模拟 txt 含抬头与指令清单', txt.includes('yupos 模拟打印') && txt.includes('ESC/POS 指令清单'))
      check('模拟 txt 含中文正文', /[\u4e00-\u9fa5]/.test(txt))
      check('出菜单 txt 正文不含价格', !/￥|\d+\.\d{2}/.test(txt.split('以下为实际要送到打印机的内容')[1] || ''))
    }
    const simTest = await call(IPC.PRINTER_TEST, { printerName: '（模拟）', paperCols: 32 })
    check('测试页走模拟通道', simTest.simulated === true && !!simTest.filePath)

    // 8d) 生产运维：一键导出诊断信息 / 一键备份数据库（含 WAL 三件套）
    const outDirInfo = await call(IPC.APP_OUTPUT_DIR)
    check('统一输出目录可查询', !!outDirInfo.dir, outDirInfo.dir)
    check(
      '默认输出目录是 yupos-诊断（不散落到桌面根目录）',
      outDirInfo.isDefault ? outDirInfo.dir.endsWith('yupos-诊断') || outDirInfo.dir.includes('yupos-诊断') : true,
      outDirInfo.dir
    )

    const diag = await call(IPC.APP_EXPORT_DIAGNOSTICS)
    check('诊断信息已导出', fs.existsSync(diag.file), diag.file)
    check('诊断导出到统一输出目录', diag.file.startsWith(outDirInfo.dir), diag.file)
    const diagTxt = fs.readFileSync(diag.file, 'utf8')
    check(
      '诊断含运行环境与数据文件尺寸',
      diagTxt.includes('运行环境') && diagTxt.includes('WAL:') && diagTxt.includes('问题清单')
    )
    check('诊断含最近日志片段', diagTxt.includes('最近日志'))

    const backup = await call(IPC.APP_BACKUP_DATABASE)
    check('数据库备份目录已创建', fs.existsSync(backup.folder), backup.folder)
    const backed = fs.readdirSync(backup.folder).sort()
    check('备份含主库与说明文件', backed.includes('yupos.db') && backed.includes('备份说明.txt'), backed.join(','))
    check('备份文件非空', (backup.totalBytes || 0) > 0, `${backup.totalBytes} 字节`)

    // 健康自检要能反映"磁盘/打印机/支付"这三件生产最关心的事
    const healthFull = await call(IPC.APP_HEALTH)
    check(
      '健康自检含运行时信息',
      typeof healthFull.runtime?.diskFreeMB === 'number' &&
        typeof healthFull.runtime?.printersConfigured === 'number' &&
        typeof healthFull.runtime?.payReady === 'boolean',
      JSON.stringify(healthFull.runtime)
    )
    check('健康自检能标出模拟模式风险', (healthFull.problems || []).some((p) => p.includes('模拟')))

    // 用户反馈过：退菜后还没点「出单到厨房」就自动出纸了。
    // 断死它：退菜只落库，工单数量不得因此增加。
    const ticketsBeforeVoid = (await call(IPC.PRINT_TICKET_LIST, { orderId })).rows.length
    const voidTarget = (await call(IPC.ORDER_DETAIL, { id: orderId })).groups.normal.find(
      (r) => r.effective_qty > 0
    )
    if (voidTarget) {
      await call(IPC.ORDER_VOID_ITEM, {
        orderId,
        itemId: voidTarget.id,
        qty: 1,
        reason: '自检：退菜不得自动出单',
        operatorId
      })
      const afterVoid = await call(IPC.ORDER_DETAIL, { id: orderId })
      const voidRow = afterVoid.groups.voided.find((r) => r.ref_item_id === voidTarget.id)
      check('退菜只落库、不自动出单', !!voidRow && !voidRow.printed_ticket_id, JSON.stringify({
        change_type: voidRow?.change_type,
        printed_ticket_id: voidRow?.printed_ticket_id
      }))
      check(
        '退菜后工单数量不变（没有偷偷多打一张）',
        (await call(IPC.PRINT_TICKET_LIST, { orderId })).rows.length === ticketsBeforeVoid,
        `${ticketsBeforeVoid} → ${(await call(IPC.PRINT_TICKET_LIST, { orderId })).rows.length}`
      )
      // 退菜单仍然可以手动出：点「出单到厨房」后应该只多出这张退菜单
      const manualVoid = await call(IPC.PRINT_KITCHEN_CHANGE, {
        orderId,
        changeType: 'VOID',
        operatorId,
        printMode: 'MANUAL'
      })
      check('退菜单可手动出单', (manualVoid.tickets || []).length >= 1, `tickets=${manualVoid.tickets?.length}`)
      check(
        '手动出单后工单数量增加',
        (await call(IPC.PRINT_TICKET_LIST, { orderId })).rows.length > ticketsBeforeVoid
      )
    }

    // 8c) 回归用户反馈：菜单里勾了「不参与厨房打印」的菜，出单到厨房不能打出来
    const noPrintDish = await call(IPC.DISH_SAVE, {
      category_id: categoryId,
      name: `自检不打印菜${stamp}`,
      price_cent: 500,
      print_kitchen: 0
    })
    const npOrder = await call(IPC.ORDER_CREATE, {
      tableNo: '7',
      items: [
        { dishId: noPrintDish.id, qty: 2 },
        { dishId: dish.id, qty: 1 }
      ]
    })
    const npKitchen = await call(IPC.PRINT_KITCHEN, { orderId: npOrder.order.id })
    const npContent = (npKitchen.tickets || []).map((t) => t.content).join('\n')
    check(
      '不打印的菜不出现在厨房单',
      !npContent.includes(`自检不打印菜${stamp}`) || npKitchen.skipped === true,
      npKitchen.skipped ? '（无可出单内容）' : '厨房单里不该有这道菜'
    )
    check('会打印的菜仍在厨房单里', npKitchen.skipped === true || npContent.includes(`自检菜品${stamp}`))

    await call(IPC.SETTING_SET, { key: 'printer.simulate', value: false })
    const simOff = await call(IPC.PRINTER_SIMULATE_STATUS)
    check('模拟打印可单独关闭（模式之外的细粒度开关仍有效）', simOff.simulate === false)

    // 8e) 运行模式切换：一个开关派生打印与支付的真实性，且不动数据
    const modeDefault = await call(IPC.SETTING_MODE)
    check(
      '运行模式可查询',
      !!modeDefault?.mode && !!modeDefault?.modeText,
      `${modeDefault?.mode}/${modeDefault?.modeText}`
    )

    // 先切生产：应把模拟开关全部关掉
    const toProd = await call(IPC.SETTING_SET_MODE, { mode: 'prod' })
    check(
      '切到生产模式：关模拟、开真实商户、关打印模拟',
      toProd.mode === 'prod' && toProd.simulate === false && toProd.mock === false && toProd.wxEnabled === true,
      JSON.stringify(toProd)
    )
    const infoInProd = await call(IPC.APP_INFO)
    check('应用信息同步反映生产模式', infoInProd.mode?.mode === 'prod' && infoInProd.mode?.modeText === '生产模式')
    check('生产模式健康自检不再提示模拟风险', !(await call(IPC.APP_HEALTH)).problems.some((p) => p.includes('模拟')))
    const dataBefore = (await call(IPC.APP_HEALTH)).data

    // 再切模拟：应把模拟开关全部打开，且数据不受影响
    const toDev = await call(IPC.SETTING_SET_MODE, { mode: 'dev' })
    check(
      '切到模拟模式：打印走 txt、支付走模拟',
      toDev.mode === 'dev' && toDev.simulate === true && toDev.mock === true && toDev.wxEnabled === false,
      JSON.stringify(toDev)
    )
    const infoInDev = await call(IPC.APP_INFO)
    check('应用信息同步反映模拟模式', infoInDev.mode?.mode === 'dev' && infoInDev.mode?.modeText === '模拟模式')
    check('模拟模式健康自检给出风险提示', (await call(IPC.APP_HEALTH)).problems.some((p) => p.includes('模拟')))
    // 关键：模式不隔离数据——切换前后业务数据条数必须完全一致
    check(
      '切模式后业务数据条数不变（菜单与订单共用一份数据）',
      JSON.stringify((await call(IPC.APP_HEALTH)).data) === JSON.stringify(dataBefore),
      `${JSON.stringify((await call(IPC.APP_HEALTH)).data)} vs ${JSON.stringify(dataBefore)}`
    )
    // 非法模式值按生产处理（安全默认：宁可不动真格，也不要误扣款）
    const badMode = await call(IPC.SETTING_SET_MODE, { mode: 'not-a-mode' })
    check('非法模式值归一化为生产模式', badMode.mode === 'prod')
    // 自检全程离线，收尾回到模拟模式
    await call(IPC.SETTING_SET_MODE, { mode: 'dev' })
    check('自检收尾恢复模拟模式', (await call(IPC.SETTING_MODE)).mode === 'dev')
    // 输出目录恢复为空，避免把自检路径留在配置里
    await call(IPC.SETTING_SET, { key: 'printer.simulateDir', value: '' })
    check('模拟目录可恢复默认（桌面）', !ctx.config.printer?.simulateDir)

    // 7) 付款码轮询：USERPAYING → 主动查询 → 自动落单
    //    这是收钱主链路，必须真的跑通（早期只打了个"未实现"的日志就卡住）
    const pollOrder = await call(IPC.ORDER_CREATE, { tableNo: '5', items: [{ dishId: dish.id, qty: 1 }] })
    const pollStart = await call(IPC.PAY_MICROPAY, {
      orderId: pollOrder.order.id,
      authCode: '120061098828009401' // 尾号 1：前两次查询仍是 USERPAYING
    })
    check('轮询起点为等待中', pollStart.result === 'waiting', pollStart.result)
    check('给出 3 秒 × 45 秒的轮询参数', pollStart.poll?.intervalMs === 3000 && pollStart.poll?.timeoutMs === 45000, JSON.stringify(pollStart.poll))

    const step1 = await ctx.pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
    check('第 1 次查询仍在支付中', step1.state === 'waiting', JSON.stringify(step1))
    const step2 = await ctx.pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
    check('第 2 次查询命中成功', step2.state === 'success', JSON.stringify(step2))

    const settledByPoll = await call(IPC.ORDER_DETAIL, { id: pollOrder.order.id })
    check('轮询成功后订单自动变为已支付', settledByPoll.order.status === ORDER_STATUS.PAID, settledByPoll.order.status)
    check('支付方式记为微信付款码', settledByPoll.order.pay_method === 'WX_MICROPAY', settledByPoll.order.pay_method)
    const step3 = await ctx.pay.pollMicropayOnce({ transactionId: pollStart.transactionId })
    check('已成功后再查询不会重复结算', step3.state === 'success', JSON.stringify(step3))

    // 超时分支：把 startedAt 推到 45 秒前，让轮询立刻判定超时并撤销
    const timeoutOrder = await call(IPC.ORDER_CREATE, { tableNo: '6', items: [{ dishId: dish.id, qty: 1 }] })
    const timeoutPay = await call(IPC.PAY_MICROPAY, {
      orderId: timeoutOrder.order.id,
      authCode: '120061098828009404' // 尾号 4：永远 USERPAYING
    })
    ctx.pay._startMicropayPolling({
      transactionId: timeoutPay.transactionId,
      orderId: timeoutOrder.order.id,
      startedAt: Date.now() - 45000
    })
    await new Promise((r) => setTimeout(r, 4500))
    const timeoutStatus = await call(IPC.PAY_STATUS, { orderId: timeoutOrder.order.id })
    const timedOutTx = timeoutStatus.payments[0]
    check(
      '等待超时后自动撤销该笔',
      ['REVERSED', 'TIMEOUT'].includes(timedOutTx?.status),
      `status=${timedOutTx?.status}${timedOutTx?.err_code_des ? ` / ${timedOutTx.err_code_des}` : ''}`
    )
    check('超时订单不会被误标为已支付', timeoutStatus.order.status === ORDER_STATUS.PENDING, timeoutStatus.order.status)

    const payStatus = await call(IPC.PAY_STATUS, { orderId: pollOrder.order.id })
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

    // 9) 打印回退语义已在生产模式窗口内验证过（见"未配置打印机时回退并带文本"）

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

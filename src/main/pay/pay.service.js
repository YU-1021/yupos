/**
 * 收款编排服务。
 *
 * 只保留**一种微信收款方式**：付款码（被扫）。
 *   收银员用扫码枪扫顾客手机上的付款码 → micropay → USERPAYING 时按 3s×45s 主动查询
 *   → 成功落单 / 明确失败 / 超时撤销（无证书时降级为"请人工核对微信后台"）
 *
 * 已移除的方式：「静态码-人工确认」（顾客扫店内二维码、自己输金额、收银员手动确认）。
 * 移除原因：顾客自己输金额容易输错，且完全依赖人肉核对到账，
 * 在大排档高峰场景里是纠纷来源。收银员扫码则金额由系统决定，不可能输错。
 *
 * 设计要点：
 *   · 轮询的单步逻辑抽成 pollMicropayOnce()，既给定时器用、也给测试直接驱动，
 *     测试不必等 3 秒一次的定时器（否则一套用例要跑几十秒）。
 *   · 轮询器按 transactionId 存放，撤销/作废时可主动停掉，避免"幽灵轮询"，
 *     把已取消的单又给结掉。
 *   · 定时器 unref()，不阻止进程退出（否则自检/打包脚本会被吊住）。
 */

import { MICROPAY_POLL } from '@shared/config.mjs'
import { WxPayClient, validateAuthCode, errCodeText, DEFINITE_FAIL_CODES } from './wxpay.client.js'
import { badRequest, notFound, payConfigError, payStateError } from '../util/errors.js'
import { PAY_METHOD, PAY_STATUS, ORDER_STATUS } from '@shared/ipc-contract.mjs'
import { formatDateTime, today } from '../util/time.js'
import { maskAuthCode, toOutTradeNo } from '../util/ids.js'

const BODY_TEXT = '餐饮消费'

export function createPayService(ctx) {
  const { logger, config, repos, store, db, emit } = ctx

  const client = new WxPayClient({
    config: config.pay.wxpay,
    logger,
    onLog: (entry) => {
      try {
        repos.payLogs.record({
          transaction_id: entry.transactionId ?? null,
          out_trade_no: entry.outTradeNo ?? null,
          api: entry.api,
          request_xml: entry.requestXml ?? null,
          response_xml: entry.responseXml ?? null,
          http_status: entry.httpStatus ?? null,
          cost_ms: entry.costMs ?? null,
          ok: entry.ok === undefined ? null : entry.ok ? 1 : 0,
          err_code: entry.errCode ?? null
        })
      } catch (err) {
        logger.warn('支付日志落库失败:', err?.message)
      }
    }
  })

  const spbillCreateIp = () => config.pay.wxpay.spbillCreateIp || ctx.net.localIPv4
  const orderNoPrefix = () => config.app.orderNoPrefix || 'Y'

  /** 进行中的轮询器：transactionId -> 句柄。用于"作废/改单时把轮询掐掉" */
  const pollers = new Map()

  function _stopPolling(transactionId) {
    const handle = pollers.get(transactionId)
    if (!handle) return
    handle.stopped = true
    if (handle.timer) clearTimeout(handle.timer)
    pollers.delete(transactionId)
  }

  /** 支付能力检查：UI 用它在设置页给出明确提示 */
  function availability() {
    const wx = config.pay.wxpay
    const problems = []
    if (!wx.mock) {
      if (!wx.appid) problems.push('未配置 appid')
      if (!wx.mchId) problems.push('未配置商户号 mch_id')
      if (!wx.apiKey) problems.push('未配置 APIv2 密钥')
    }
    return {
      mock: !!wx.mock,
      ready: problems.length === 0,
      problems,
      reverseFallback: !!config.pay.allowReverseFallback,
      poll: { intervalMs: MICROPAY_POLL.intervalMs, timeoutMs: MICROPAY_POLL.timeoutMs },
      spbillCreateIp: spbillCreateIp()
    }
  }

  function assertPayable() {
    if (config.pay.wxpay.mock) return
    client.assertConfigured()
  }

  function resolveOrder(orderId) {
    return repos.orders.openOrder(orderId)
  }

  /** 同一订单不允许存在第二笔进行中的微信支付，避免重复扣款 */
  function findActiveTransaction(orderId) {
    return db.get(
      `SELECT * FROM pay_transaction
       WHERE order_id = ? AND method = 'WX_MICROPAY' AND status IN ('INIT','WAITING')
       ORDER BY id DESC LIMIT 1`,
      [orderId]
    )
  }

  function createTransaction(order, method, amountCent, operatorId) {
    const payNo = store.nextPayNo(today().replace(/-/g, ''))
    const { id } = store.insert('pay_transaction', {
      order_id: order.id,
      pay_no: payNo,
      method,
      amount_cent: amountCent,
      status: PAY_STATUS.INIT,
      out_trade_no: toOutTradeNo(order.order_no),
      operator_id: operatorId ?? null,
      created_at: formatDateTime()
    })
    return store.getById('pay_transaction', id)
  }

  function updateTransaction(id, patch) {
    return store.update('pay_transaction', id, { ...patch, updated_at: formatDateTime() })
  }

  /**
   * 把支付成功落到订单上（唯一入口）。
   * 幂等：`WHERE status='PENDING'` 保证重复回调不会把已结的单再结一次。
   */
  function settleOrderSuccess(order, { transaction, method, operatorId, finishedAt }) {
    return db.tx(() => {
      const now = finishedAt || formatDateTime()
      db.run(
        `UPDATE "order"
         SET status = ?, pay_method = ?, paid_cent = total_cent, paid_at = ?, updated_at = ?
         WHERE id = ? AND status = 'PENDING'`,
        [ORDER_STATUS.PAID, method, now, now, order.id]
      )
      if (transaction) {
        db.run(
          `UPDATE pay_transaction
           SET status = ?, transaction_id = COALESCE(?, transaction_id),
               trade_state = COALESCE(?, trade_state), finished_at = ?, updated_at = ?
           WHERE id = ?`,
          [
            PAY_STATUS.SUCCESS,
            transaction.transaction_id ?? null,
            transaction.trade_state ?? 'SUCCESS',
            now,
            now,
            transaction.id
          ]
        )
      }
      const fresh = db.get('SELECT * FROM "order" WHERE id = ?', [order.id])
      emit?.('event:orderChanged', { orderId: order.id, status: fresh?.status })
      return fresh
    })
  }

  /** 归集可用的支付方式（UI 渲染用）：只有现金与付款码 */
  function methodOptions() {
    return [
      { method: PAY_METHOD.WX_MICROPAY, label: '微信付款码（扫顾客）', needAuthCode: true, enabled: true },
      { method: PAY_METHOD.CASH, label: '现金', needAuthCode: false, enabled: true }
    ]
  }

  return {
    client,
    availability,
    methodOptions,

    /**
     * 发起收款。只有一种方式：扫顾客付款码。
     * @param {{ orderId:number, method?:string, operatorId?:number, authCode?:string, amountCent?:number }} input
     */
    async create(input = {}) {
      assertPayable()
      const order = resolveOrder(input.orderId)
      const method = input.method || PAY_METHOD.WX_MICROPAY
      const amountCent = Number(input.amountCent ?? order.total_cent)
      if (!Number.isFinite(amountCent) || amountCent <= 0) {
        throw badRequest('收款金额必须大于 0')
      }
      if (method !== PAY_METHOD.WX_MICROPAY) {
        throw badRequest(`只支持扫码收款（${PAY_METHOD.WX_MICROPAY}），收到「${method}」`)
      }

      // 同一单已有进行中的流水：直接复用，避免重复扣款
      const active = findActiveTransaction(order.id)
      if (active) {
        logger.info(`订单 ${order.order_no} 已存在进行中的支付流水 #${active.id}，复用`)
        return { mode: 'micropay', transaction: active, reused: true }
      }

      const check = validateAuthCode(input.authCode)
      if (!check.ok) throw badRequest(check.message)
      return this.micropay({
        orderId: order.id,
        authCode: check.value,
        operatorId: input.operatorId,
        amountCent
      })
    },

    /**
     * 付款码支付（被扫）。
     */
    async micropay({ orderId, authCode, operatorId, amountCent }) {
      assertPayable()
      const check = validateAuthCode(authCode)
      if (!check.ok) throw badRequest(check.message)

      const order = resolveOrder(orderId)
      const amount = Number(amountCent ?? order.total_cent)
      if (amount <= 0) throw badRequest('收款金额必须大于 0')

      const tx = createTransaction(order, PAY_METHOD.WX_MICROPAY, amount, operatorId)
      const startedAt = Date.now()
      updateTransaction(tx.id, { status: PAY_STATUS.WAITING, auth_code_tail: maskAuthCode(check.value) })

      const resp = await client.micropay({
        outTradeNo: tx.out_trade_no,
        totalFeeCent: amount,
        body: `${config.app.shopName}-${BODY_TEXT}`,
        authCode: check.value,
        spbillCreateIp: spbillCreateIp(),
        attach: order.order_no
      })

      const outcome = classifyMicropayResponse(resp)

      if (outcome.type === 'success') {
        const fresh = settleOrderSuccess(order, {
          transaction: { ...tx, transaction_id: resp.transaction_id, trade_state: 'SUCCESS' },
          method: PAY_METHOD.WX_MICROPAY,
          operatorId
        })
        updateTransaction(tx.id, { status: PAY_STATUS.SUCCESS, finished_at: formatDateTime() })
        return { mode: 'micropay', result: 'success', transactionId: tx.id, order: fresh }
      }

      if (outcome.type === 'need-query') {
        updateTransaction(tx.id, { status: PAY_STATUS.WAITING, err_code: outcome.errCode, err_code_des: outcome.message })
        // P5：启动 3s × 45s 轮询（当前仅注册占位，返回 WAITING 让 UI 明确显示状态）
        this._startMicropayPolling({ transactionId: tx.id, orderId: order.id, startedAt })
        return {
          mode: 'micropay',
          result: 'waiting',
          transactionId: tx.id,
          errCode: outcome.errCode,
          message: outcome.message,
          poll: { intervalMs: MICROPAY_POLL.intervalMs, timeoutMs: MICROPAY_POLL.timeoutMs }
        }
      }

      // 明确失败
      updateTransaction(tx.id, {
        status: PAY_STATUS.FAIL,
        err_code: outcome.errCode,
        err_code_des: outcome.message,
        finished_at: formatDateTime()
      })
      return {
        mode: 'micropay',
        result: 'fail',
        transactionId: tx.id,
        errCode: outcome.errCode,
        message: outcome.message
      }
    },

    /**
     * 轮询单步：查一次微信，按结果落库并返回本步结论。
     *
     * 抽成单独方法有两个好处：
     *   1. 定时器只负责"按时调用我"，状态推进全在这里，逻辑只有一份；
     *   2. 测试可以直接连续调用它，不必等 3 秒一次的定时器。
     *
     * @returns {Promise<{state:'success'|'waiting'|'fail'|'unknown', tradeState?:string, message?:string}>}
     */
    async pollMicropayOnce({ transactionId } = {}) {
      const tx = store.getById('pay_transaction', transactionId)
      if (!tx) throw notFound('支付流水不存在')
      if (tx.status === PAY_STATUS.SUCCESS) return { state: 'success', tradeState: 'SUCCESS' }
      if (tx.status === PAY_STATUS.FAIL) return { state: 'fail', message: tx.err_code_des || '支付失败' }

      let resp
      try {
        resp = await client.orderQuery({ outTradeNo: tx.out_trade_no })
      } catch (err) {
        // 网络抖动不算失败：保持等待，交给下一轮
        logger.warn(`查询支付状态失败（流水 #${tx.id}）：${err?.message}`)
        return { state: 'unknown', message: err?.message || '查询失败' }
      }

      const tradeState = resp.trade_state || ''
      if (tradeState === 'SUCCESS') {
        const order = db.get('SELECT * FROM "order" WHERE id = ?', [tx.order_id])
        if (order && order.status === ORDER_STATUS.PENDING) {
          settleOrderSuccess(order, {
            transaction: { ...tx, transaction_id: resp.transaction_id, trade_state: 'SUCCESS' },
            method: PAY_METHOD.WX_MICROPAY
          })
        }
        updateTransaction(tx.id, {
          status: PAY_STATUS.SUCCESS,
          transaction_id: resp.transaction_id ?? tx.transaction_id,
          trade_state: 'SUCCESS',
          finished_at: formatDateTime()
        })
        logger.info(`付款码支付成功：订单流水 #${tx.id}，微信单号 ${resp.transaction_id || '-'}`)
        _stopPolling(tx.id)
        emit?.('event:payProgress', { transactionId: tx.id, phase: 'success', message: '支付成功' })
        emit?.('event:orderChanged', { orderId: tx.order_id, status: ORDER_STATUS.PAID })
        return { state: 'success', tradeState }
      }

      if (['PAYERROR', 'CLOSED', 'REVOKED', 'REFUND'].includes(tradeState)) {
        updateTransaction(tx.id, {
          status: PAY_STATUS.FAIL,
          trade_state: tradeState,
          err_code_des: resp.trade_state_desc || errCodeText(resp.err_code),
          finished_at: formatDateTime()
        })
        _stopPolling(tx.id)
        const message = resp.trade_state_desc || '支付失败'
        emit?.('event:payProgress', { transactionId: tx.id, phase: 'fail', message })
        return { state: 'fail', tradeState, message }
      }

      // USERPAYING / NOTPAY 等：继续等
      updateTransaction(tx.id, { status: PAY_STATUS.WAITING, trade_state: tradeState || tx.trade_state })
      return { state: 'waiting', tradeState }
    },

    /** 主动停止某笔流水的轮询（作废订单、手动改单时调用，避免幽灵轮询把单结了） */
    stopMicropayPolling(transactionId) {
      _stopPolling(transactionId)
    },

    /**
     * 启动轮询：3 秒一次、最长 45 秒。
     * 超时后按微信要求先等够 15 秒再撤销；没有证书则降级为"请人工核对微信后台"。
     */
    _startMicropayPolling({ transactionId, orderId, startedAt }) {
      const deadline = (startedAt || Date.now()) + MICROPAY_POLL.timeoutMs
      _stopPolling(transactionId)
      const handle = { stopped: false, timer: null }
      pollers.set(transactionId, handle)

      emit?.('event:payProgress', {
        transactionId,
        phase: 'waiting',
        message: '顾客正在输入密码，等待确认中…'
      })

      const schedule = (delay) => {
        if (handle.stopped) return
        handle.timer = setTimeout(tick, delay)
        // 不阻止进程退出：自检/打包脚本不跑完不该被一个定时器吊住
        handle.timer.unref?.()
      }

      const tick = async () => {
        if (handle.stopped) return
        if (Date.now() >= deadline) return finishTimeout()
        const step = await this.pollMicropayOnce({ transactionId })
        if (handle.stopped) return
        if (step.state === 'success' || step.state === 'fail') {
          _stopPolling(transactionId)
          return
        }
        schedule(MICROPAY_POLL.intervalMs)
      }

      const finishTimeout = async () => {
        _stopPolling(transactionId)
        const tx = store.getById('pay_transaction', transactionId)
        if (!tx || tx.status === PAY_STATUS.SUCCESS) return

        // 微信要求：支付后至少 15 秒才允许撤销
        const elapsed = Date.now() - (startedAt || Date.now())
        const waitMore = Math.max(0, MICROPAY_POLL.reverseMinDelayMs - elapsed)
        if (waitMore > 0) await new Promise((r) => setTimeout(r, waitMore).unref?.())

        const certReady = config.pay.wxpay.certFile
        if (!config.pay.wxpay.mock && !certReady) {
          updateTransaction(transactionId, {
            status: PAY_STATUS.TIMEOUT,
            err_code_des: '等待超时且未配置证书，无法自动撤销：请在微信商户后台核对后再处理'
          })
          logger.warn(`付款码支付超时（流水 #${transactionId}），无证书无法撤销，已提示人工核对`)
          emit?.('event:payProgress', {
            transactionId,
            phase: 'timeout',
            message: '等待超时。请到微信商户后台确认是否已扣款，未扣款可让顾客重扫'
          })
          return
        }

        try {
          const resp = await client.reverse({ outTradeNo: tx.out_trade_no })
          const ok = resp.return_code === 'SUCCESS' && resp.recall !== 'Y'
          updateTransaction(transactionId, {
            status: ok ? PAY_STATUS.REVERSED : PAY_STATUS.TIMEOUT,
            trade_state: ok ? 'REVOKED' : tx.trade_state,
            err_code_des: ok ? '等待超时，已撤销该笔' : '等待超时，撤销结果未确认',
            finished_at: formatDateTime()
          })
          logger.info(`付款码支付超时（流水 #${transactionId}）：${ok ? '已撤销' : '撤销未确认'}`)
          emit?.('event:payProgress', {
            transactionId,
            phase: ok ? 'reversed' : 'timeout',
            message: ok ? '等待超时，该笔已撤销，请让顾客重新扫码' : '等待超时，撤销结果未确认，请核对微信后台'
          })
        } catch (err) {
          updateTransaction(transactionId, {
            status: PAY_STATUS.TIMEOUT,
            err_code_des: `等待超时且撤销失败：${err?.message || '未知错误'}，请核对微信后台`
          })
          logger.error(`付款码支付超时后撤销失败（流水 #${transactionId}）：${err?.message}`)
          emit?.('event:payProgress', {
            transactionId,
            phase: 'timeout',
            message: '等待超时且撤销失败，请立即到微信商户后台核对'
          })
        }
      }

      schedule(MICROPAY_POLL.intervalMs)
    },

    /**
     * 主动查询订单状态（本地 SQLite + 可选向微信发起 orderquery）。
     */
    async query({ transactionId, outTradeNo, remote = false } = {}) {
      const tx = transactionId
        ? store.getById('pay_transaction', transactionId)
        : db.get('SELECT * FROM pay_transaction WHERE out_trade_no = ? ORDER BY id DESC LIMIT 1', [outTradeNo])
      if (!tx) throw notFound('支付流水不存在')

      let remoteResult = null
      if (remote && tx.status !== PAY_STATUS.SUCCESS) {
        remoteResult = await client.orderQuery({ outTradeNo: tx.out_trade_no })
        const patch = {
          trade_state: remoteResult.trade_state || tx.trade_state,
          err_code: remoteResult.err_code ?? null,
          err_code_des: remoteResult.err_code_des ?? null
        }
        if (remoteResult.trade_state === 'SUCCESS') {
          patch.status = PAY_STATUS.SUCCESS
          patch.transaction_id = remoteResult.transaction_id
          patch.finished_at = formatDateTime()
        } else if (['PAYERROR', 'CLOSED', 'REVOKED'].includes(remoteResult.trade_state)) {
          patch.status = PAY_STATUS.FAIL
          patch.finished_at = formatDateTime()
        }
        updateTransaction(tx.id, patch)

        if (remoteResult.trade_state === 'SUCCESS' && !tx.transaction_id) {
          const order = db.get('SELECT * FROM "order" WHERE id = ?', [tx.order_id])
          if (order && order.status === ORDER_STATUS.PENDING) {
            settleOrderSuccess(order, { transaction: { ...tx, ...patch }, method: tx.method })
          }
        }
      }

      return {
        transaction: store.getById('pay_transaction', tx.id),
        remote: remoteResult
      }
    },

    /** 撤销（需双向证书；缺证书时按配置降级为人工处理） */
    async reverse({ transactionId, reason } = {}) {
      const tx = store.getById('pay_transaction', transactionId)
      if (!tx) throw notFound('支付流水不存在')
      if (tx.status === PAY_STATUS.SUCCESS) throw payStateError('该笔已支付成功，不能撤销，请改用退款流程')

      const certFile = config.pay.wxpay.certFile
      const keyFile = config.pay.wxpay.keyFile
      if (!config.pay.wxpay.mock && !certFile) {
        const msg = '未配置商户 API 证书，无法调用撤销接口'
        if (config.pay.allowReverseFallback) {
          logger.warn(`${msg}，按配置降级为人工处理（流水 #${tx.id}）`)
          updateTransaction(tx.id, { status: PAY_STATUS.TIMEOUT, err_code_des: msg })
          return { reversed: false, fallback: true, message: msg }
        }
        throw payConfigError(msg)
      }

      const resp = await client.reverse({ outTradeNo: tx.out_trade_no })
      const ok = resp.return_code === 'SUCCESS' && resp.result_code === 'SUCCESS' && resp.recall !== 'Y'
      updateTransaction(tx.id, {
        status: ok ? PAY_STATUS.REVERSED : PAY_STATUS.TIMEOUT,
        err_code: resp.err_code ?? null,
        err_code_des: resp.err_code_des || reason || null,
        finished_at: ok ? formatDateTime() : tx.finished_at
      })
      logger.info(`撤销订单 ${tx.out_trade_no}: ${ok ? '成功' : '未确认'}`)
      return { reversed: ok, fallback: false, message: ok ? '已撤销' : errCodeText(resp.err_code) }
    },

    /** 现金收款（大排档高频场景，一并纳入审计） */
    async payCash({ orderId, operatorId, amountCent } = {}) {
      if (!operatorId) throw payStateError('现金收款必须记录操作员')
      const order = resolveOrder(orderId)
      const amount = Number(amountCent ?? order.total_cent)
      const tx = createTransaction(order, PAY_METHOD.CASH, amount, operatorId)
      const fresh = settleOrderSuccess(order, {
        transaction: { ...tx, trade_state: 'CASH' },
        method: PAY_METHOD.CASH,
        operatorId
      })
      updateTransaction(tx.id, { status: PAY_STATUS.SUCCESS, finished_at: formatDateTime() })
      return { order: fresh, transaction: store.getById('pay_transaction', tx.id) }
    },

    /** 收款页汇总：订单 + 进行中/历史支付流水 */
    async status({ orderId } = {}) {
      const order = store.getById('order', orderId)
      if (!order) throw notFound('订单不存在')
      const payments = db.all('SELECT * FROM pay_transaction WHERE order_id = ? ORDER BY id DESC', [orderId])
      return { order, payments, availability: availability() }
    },

    errCodeText
  }
}

/** 付款码支付响应分类：成功 / 需查询 / 明确失败 */
export function classifyMicropayResponse(resp) {
  const returnOk = resp.return_code === 'SUCCESS'
  if (!returnOk) {
    return { type: 'fail', errCode: resp.return_code, message: resp.return_msg || '通信失败' }
  }
  if (resp.result_code === 'SUCCESS' && (resp.trade_type === 'MICROPAY' || !resp.trade_type)) {
    return { type: 'success', message: '支付成功' }
  }
  const code = resp.err_code || 'UNKNOWN'
  if (code === 'USERPAYING' || code === 'SYSTEMERROR' || code === 'BANKERROR') {
    return { type: 'need-query', errCode: code, message: errCodeText(code, resp.err_code_des) }
  }
  if (DEFINITE_FAIL_CODES.has(code)) {
    return { type: 'fail', errCode: code, message: errCodeText(code, resp.err_code_des) }
  }
  // 未识别错误码：保守处理为"结果未知"，走查询确认
  return { type: 'need-query', errCode: code, message: errCodeText(code, resp.err_code_des) }
}

/**
 * 收款编排服务。
 *
 * 两种模式共用同一套支付流水（pay_transaction）与订单状态机：
 *   模式A 付款码（被扫）：micropay → USERPAYING/SYSTEMERROR → 3s×45s 主动轮询 → 撤销兜底
 *   模式B 静态码（主扫）：unifiedorder(NATIVE) 出码 → 轮询提示 → 收银员人工确认
 *
 * 本阶段（框架）已完成：可用性检查、出码、发起被扫、查询、撤销、人工确认、状态汇总。
 * 轮询循环在 P5 阶段接入（pay.poll.js），届时仅替换 _startMicropayPolling 的实现。
 */

import { WxPayClient, validateAuthCode, errCodeText, DEFINITE_FAIL_CODES } from './wxpay.client.js'
import { badRequest, notFound, payConfigError, payStateError } from '../util/errors.js'
import { PAY_METHOD, PAY_STATUS, ORDER_STATUS } from '@shared/ipc-contract.mjs'
import { formatDateTime, toWxTime, today } from '../util/time.js'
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
      defaultMode: config.pay.defaultMode,
      qrPolling: !!config.pay.enableQrPolling,
      reverseFallback: !!config.pay.allowReverseFallback,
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
       WHERE order_id = ? AND method IN ('WX_MICROPAY','WX_STATIC_MANUAL')
         AND status IN ('INIT','WAITING')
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

  /** 把支付成功落到订单上（唯一入口，被扫成功与人工确认共用） */
  function settleOrderSuccess(order, { transaction, method, operatorId, confirmedBy = null, finishedAt }) {
    return db.tx(() => {
      const now = finishedAt || formatDateTime()
      db.run(
        `UPDATE "order"
         SET status = ?, pay_method = ?, paid_cent = total_cent, paid_at = ?,
             confirmed_by = COALESCE(?, confirmed_by), updated_at = ?
         WHERE id = ? AND status = 'PENDING'`,
        [ORDER_STATUS.PAID, method, now, confirmedBy, now, order.id]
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

  /** 归集订单当日可用的支付方式清单（UI 渲染用） */
  function methodOptions() {
    return [
      { method: PAY_METHOD.WX_MICROPAY, label: '微信付款码（被扫）', needAuthCode: true, enabled: true },
      { method: PAY_METHOD.WX_STATIC_MANUAL, label: '静态码-人工确认', needAuthCode: false, enabled: true },
      { method: PAY_METHOD.CASH, label: '现金', needAuthCode: false, enabled: true }
    ]
  }

  return {
    client,
    availability,
    methodOptions,

    /**
     * 发起收款。
     * @param {{ orderId:number, method?:string, operatorId?:number, authCode?:string, amountCent?:number }} input
     */
    async create(input = {}) {
      assertPayable()
      const order = resolveOrder(input.orderId)
      const method =
        input.method || (config.pay.defaultMode === 'micropay' ? PAY_METHOD.WX_MICROPAY : PAY_METHOD.WX_STATIC_MANUAL)
      const amountCent = Number(input.amountCent ?? order.total_cent)
      if (!Number.isFinite(amountCent) || amountCent <= 0) {
        throw badRequest('收款金额必须大于 0')
      }

      const active = findActiveTransaction(order.id)
      if (active) {
        logger.info(`订单 ${order.order_no} 已存在进行中的支付流水 #${active.id}，复用`)
        if (active.code_url) {
          return { mode: 'static', transaction: active, codeUrl: active.code_url, reused: true }
        }
        if (active.method === PAY_METHOD.WX_MICROPAY) {
          return { mode: 'micropay', transaction: active, reused: true }
        }
      }

      if (method === PAY_METHOD.WX_MICROPAY) {
        const check = validateAuthCode(input.authCode)
        if (!check.ok) throw badRequest(check.message)
        return this.micropay({
          orderId: order.id,
          authCode: check.value,
          operatorId: input.operatorId,
          amountCent
        })
      }

      if (method === PAY_METHOD.WX_STATIC_MANUAL) {
        return this.createStaticCode({ orderId: order.id, operatorId: input.operatorId, amountCent })
      }

      throw badRequest(`暂不支持通过该入口发起「${method}」收款`)
    },

    /**
     * 模式B：统一下单（NATIVE）取 code_url，由前端渲染二维码。
     */
    async createStaticCode({ orderId, operatorId, amountCent }) {
      assertPayable()
      const order = resolveOrder(orderId)
      const amount = Number(amountCent ?? order.total_cent)
      if (amount <= 0) throw badRequest('收款金额必须大于 0')

      const tx = createTransaction(order, PAY_METHOD.WX_STATIC_MANUAL, amount, operatorId)
      const outTradeNo = tx.out_trade_no

      const resp = await client.unifiedorder({
        outTradeNo,
        totalFeeCent: amount,
        body: `${config.app.shopName}-${BODY_TEXT}`,
        spbillCreateIp: spbillCreateIp(),
        attach: order.order_no,
        timeExpire: toWxTime(new Date(Date.now() + 2 * 60 * 60 * 1000))
      })

      const patch = { trade_type: resp.trade_type || 'NATIVE' }
      if (resp.return_code === 'SUCCESS' && resp.result_code === 'SUCCESS' && resp.code_url) {
        patch.code_url = resp.code_url
        patch.status = PAY_STATUS.WAITING
      } else {
        patch.status = PAY_STATUS.FAIL
        patch.err_code = resp.err_code || resp.return_msg || 'UNKNOWN'
        patch.err_code_des = errCodeText(resp.err_code, resp.err_msg || resp.return_msg)
        patch.finished_at = formatDateTime()
      }
      const updated = updateTransaction(tx.id, patch)
      const fresh = store.getById('pay_transaction', tx.id)

      if (fresh.status === PAY_STATUS.FAIL) {
        throw payStateError(fresh.err_code_des || '生成收款二维码失败', { errCode: fresh.err_code })
      }

      logger.info(`静态码已出码: 订单 ${order.order_no} 金额 ${(amount / 100).toFixed(2)} 元`)
      return { mode: 'static', transaction: fresh, codeUrl: fresh.code_url, updated }
    },

    /**
     * 模式A：付款码支付（被扫）。本轮完成后接入 3s×45s 轮询。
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
          poll: { intervalMs: 3000, timeoutMs: 45000 }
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

    /** 占位：P5 接入真正的轮询循环 */
    _startMicropayPolling({ transactionId }) {
      logger.warn(`付款码轮询尚未实现（P5 阶段），支付流水 #${transactionId} 保持等待中`)
      emit?.('event:payProgress', {
        transactionId,
        phase: 'waiting',
        message: '顾客正在输入密码，等待确认中…',
        implemented: false
      })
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

    /**
     * 模式B：收银员核对到账后人工确认收款。
     * 强制记录操作员，满足"支付方式=静态码-人工确认 + 操作员"的审计要求。
     */
    async confirmManual({ transactionId, operatorId, note } = {}) {
      if (!operatorId) {
        throw payStateError('人工确认收款必须记录操作员，请先登录')
      }
      const tx = store.getById('pay_transaction', transactionId)
      if (!tx) throw notFound('支付流水不存在')
      if (tx.status === PAY_STATUS.SUCCESS) throw payStateError('该笔已确认收款，请勿重复操作')

      const order = db.get('SELECT * FROM "order" WHERE id = ?', [tx.order_id])
      if (!order) throw notFound('订单不存在')
      if (order.status !== ORDER_STATUS.PENDING) {
        throw payStateError(`订单当前状态为「${order.status}」，不能确认收款`)
      }

      const now = formatDateTime()
      const fresh = settleOrderSuccess(order, {
        transaction: { ...tx, trade_state: 'MANUAL_CONFIRMED' },
        method: PAY_METHOD.WX_STATIC_MANUAL,
        operatorId,
        confirmedBy: operatorId,
        finishedAt: now
      })
      if (note) updateTransaction(tx.id, { err_code_des: String(note).slice(0, 200) })

      logger.info(
        `人工确认收款：订单 ${order.order_no} 金额 ${(tx.amount_cent / 100).toFixed(2)} 元 操作员 #${operatorId}`
      )
      return { order: fresh, transaction: store.getById('pay_transaction', tx.id) }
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

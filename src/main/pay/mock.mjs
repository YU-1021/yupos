/**
 * 微信支付本地模拟（mock），仅在 config.pay.wxpay.mock = true 时启用。
 *
 * 用途：没有真实商户号、或不在门店网络时，仍能把
 *   「付款码支付 → USERPAYING → 3s 轮询 → 成功/失败/超时」
 *   「NATIVE 出码 → 轮询到账 → 人工确认」
 * 两条链路完整跑通。这是验收与自测的关键开关。
 *
 * 约定（按付款码尾号决定行为，便于人工构造用例）：
 *   …0 / …6  → 直接支付成功
 *   …1 / …2  → 首次返回 USERPAYING，查询第 2 次后成功
 *   …3       → 余额不足 NOTENOUGH（明确失败）
 *   …4       → 一直 USERPAYING（用于验证 45 秒超时与撤销分支）
 *   …5       → 系统错误 SYSTEMERROR（验证"立即查询"分支）
 *   其他      → 直接成功
 *
 * 金额尾数约定（配合静态码场景）：
 *   非整数元（如 12.34）→ NATIVE 扫码后需要 2 次查询才变为 SUCCESS
 */

const store = new Map() // out_trade_no -> { state, queries, ... }

function lastDigit(v) {
  const m = /(\d)$/.exec(String(v || ''))
  return m ? m[1] : '0'
}

function ok(body) {
  return { return_code: 'SUCCESS', return_msg: 'OK', result_code: 'SUCCESS', ...body }
}

function fail(errCode, errCodeDes, extra = {}) {
  return {
    return_code: 'SUCCESS',
    return_msg: 'OK',
    result_code: 'FAIL',
    err_code: errCode,
    err_code_des: errCodeDes,
    ...extra
  }
}

export async function mockRequest(api, params) {
  await new Promise((r) => setTimeout(r, 60)) // 模拟网络往返

  const outTradeNo = params.out_trade_no

  if (api === 'micropay') {
    const d = lastDigit(params.auth_code)
    if (d === '3') {
      return fail('NOTENOUGH', '余额不足')
    }
    if (d === '5') {
      return fail('SYSTEMERROR', '系统错误')
    }
    if (d === '1' || d === '2' || d === '4') {
      store.set(outTradeNo, { state: 'USERPAYING', queries: 0, tail: d })
      return fail('USERPAYING', '用户支付中，需要输入密码', { trade_type: 'MICROPAY' })
    }
    return ok({
      trade_type: 'MICROPAY',
      openid: 'mock-openid',
      bank_type: 'OTHERS',
      total_fee: Number(params.total_fee || 0),
      cash_fee: Number(params.total_fee || 0),
      fee_type: 'CNY',
      transaction_id: `MOCK${Date.now()}`,
      out_trade_no: outTradeNo,
      time_end: fmtWx(new Date())
    })
  }

  if (api === 'unifiedorder') {
    store.set(outTradeNo, { state: 'NOTPAY', queries: 0 })
    return ok({
      trade_type: 'NATIVE',
      prepay_id: `mockprepay${Date.now()}`,
      code_url: `weixin://wxpay/bizpayurl?pr=MOCK${outTradeNo}`
    })
  }

  if (api === 'orderquery') {
    const rec = store.get(outTradeNo || params.transaction_id) || { state: 'NOTPAY', queries: 0 }
    rec.queries = (rec.queries || 0) + 1

    // 付款码 USERPAYING：第 2 次查询起成功；尾号 4 永远保持 USERPAYING
    if (rec.state === 'USERPAYING') {
      if (rec.tail === '4') {
        store.set(outTradeNo, rec)
        return ok({ trade_state: 'USERPAYING', trade_state_desc: '用户支付中', trade_type: 'MICROPAY' })
      }
      if (rec.queries >= 2) {
        store.set(outTradeNo, { ...rec, state: 'SUCCESS' })
        return ok(successBody(outTradeNo, params.total_fee))
      }
      store.set(outTradeNo, rec)
      return ok({ trade_state: 'USERPAYING', trade_state_desc: '用户支付中', trade_type: 'MICROPAY' })
    }

    // NATIVE：未支付时第 2 次查询自动转为已支付，便于验证轮询→提示→人工确认
    if (rec.state === 'NOTPAY') {
      if (rec.queries >= 2) {
        store.set(outTradeNo, { ...rec, state: 'SUCCESS' })
        return ok(successBody(outTradeNo, params.total_fee))
      }
      store.set(outTradeNo, rec)
      return ok({ trade_state: 'NOTPAY', trade_state_desc: '未支付', trade_type: 'NATIVE' })
    }

    store.set(outTradeNo, rec)
    return ok(successBody(outTradeNo, params.total_fee))
  }

  if (api === 'reverse') {
    store.set(outTradeNo, { state: 'REVOKED', queries: 0 })
    return ok({ recall: 'N' })
  }

  return fail('PARAM_ERROR', `mock 未实现的接口: ${api}`)
}

function successBody(outTradeNo, totalFee) {
  return {
    trade_state: 'SUCCESS',
    trade_state_desc: '支付成功',
    trade_type: 'MICROPAY',
    openid: 'mock-openid',
    bank_type: 'OTHERS',
    total_fee: Number(totalFee || 0),
    cash_fee: Number(totalFee || 0),
    fee_type: 'CNY',
    transaction_id: `MOCK${Date.now()}`,
    out_trade_no: outTradeNo,
    time_end: fmtWx(new Date())
  }
}

function fmtWx(d) {
  const p = (n) => String(n).padStart(2, '0')
  return (
    `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}` +
    `${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`
  )
}

/** 供开发调试：清空 mock 状态 */
export function resetMock() {
  store.clear()
}

<script setup>
/**
 * 收银模块
 *
 * 职责：只做"把钱收对"。
 *   1. 收取点单模块开出的待支付订单（左侧列表选中 → 右侧结算）
 *   2. 快餐式快捷收款：临时加菜并直接结算（打包带走场景）
 *
 * 收款两种模式（需求模式A/模式B）集中在这里：
 *   模式A 付款码（被扫）：扫码枪读顾客付款码 → micropay
 *   模式B 静态码（主扫）：本机出示二维码 → 收银员核对到账 → 手动确认
 */
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import QRCode from 'qrcode'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { printTextDocument } from '../utils/printWindow.js'

const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

const openOrders = ref([])
const tableFilter = ref('')
const active = ref(null) // { order, items, payments }
const mode = ref('static')
const authCode = ref('')
const busy = ref(false)
const progress = ref(null)
const confirmChecked = ref(false)
const qrDataUrl = ref('')
const qrText = ref('')
const scanInput = ref(null)

/** 快捷收款：临时加菜 */
const quick = ref({ enabled: false, tableNo: '', items: [] })
const dishes = ref([])
const quickKeyword = ref('')

const TABLE_PRESETS = Array.from({ length: 12 }, (_, i) => String(i + 1))

let offProgress = null
let offOrderChanged = null

const order = computed(() => active.value?.order || null)
const items = computed(() => active.value?.items || [])
const payments = computed(() => active.value?.payments || [])
const activePayment = computed(
  () => payments.value.find((p) => ['INIT', 'WAITING'].includes(p.status)) || payments.value[0] || null
)
const availability = computed(() => session.appInfo?.pay || {})

const filteredOrders = computed(() =>
  tableFilter.value ? openOrders.value.filter((o) => o.table_no === tableFilter.value) : openOrders.value
)

const quickTotal = computed(() => quick.value.items.reduce((s, i) => s + i.price_cent * i.qty, 0))

const quickDishes = computed(() => {
  const kw = quickKeyword.value.trim()
  const list = dishes.value.filter((d) => d.is_enabled)
  if (!kw) return list.slice(0, 60)
  return list.filter((d) => d.name.includes(kw) || (d.code || '').includes(kw)).slice(0, 60)
})

/** 加上快捷加菜后的应收 */
const payableTotal = computed(() => {
  const base = Number(order.value?.total_cent || 0)
  return quick.value.enabled ? base + quickTotal.value : base
})

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

// ─────────────────────────── 数据加载 ───────────────────────────

async function loadOpenOrders() {
  const res = await api.order.openList({})
  openOrders.value = res.rows
  if (active.value && !res.rows.some((r) => r.id === active.value.order.id)) {
    // 当前单已结账/作废：刷新为最新状态，界面会切到"已完成"提示
    await refreshActive()
  }
}

async function refreshActive() {
  if (!active.value) return
  const detail = await api.order.detail(active.value.order.id)
  active.value = detail
  const waiting = detail.payments.find((p) => ['INIT', 'WAITING'].includes(p.status))
  const codeUrl = (waiting || detail.payments[0])?.code_url
  if (codeUrl) await renderQr(codeUrl)
  else {
    qrDataUrl.value = ''
    qrText.value = ''
  }
}

async function selectOrder(row) {
  quick.value.enabled = false
  active.value = await api.order.detail(row.id)
  confirmChecked.value = false
  progress.value = null
  await refreshActive()
  nextTick(() => scanInput.value?.focus())
}

async function selectById(id) {
  const detail = await api.order.detail(id)
  active.value = detail
  confirmChecked.value = false
  await refreshActive()
}

async function renderQr(text) {
  qrText.value = text
  try {
    qrDataUrl.value = await QRCode.toDataURL(text, { margin: 1, width: 260 })
  } catch (err) {
    qrDataUrl.value = ''
    toast.error(`二维码生成失败：${err.message}`)
  }
}

// ─────────────────────────── 收款 ───────────────────────────

/** 把快捷加菜先落到订单上（收款前必须入库，避免只收了钱没记菜） */
async function applyQuickAdditions(orderId) {
  if (!quick.value.items.length) return
  await api.order.addItems({
    orderId,
    items: quick.value.items.map((i) => ({ dishId: i.dishId, qty: i.qty }))
  })
  quick.value.items = []
}

async function createStaticCode() {
  busy.value = true
  try {
    await applyQuickAdditions(order.value.id)
    await selectById(order.value.id)
    const res = await api.pay.create({ orderId: order.value.id, method: 'WX_STATIC_MANUAL' })
    if (res.codeUrl) await renderQr(res.codeUrl)
    await refreshActive()
    await loadOpenOrders()
    toast.success('收款码已生成，请提示顾客扫码付款')
  } catch (err) {
    toast.fromError(err, '出码失败：')
  } finally {
    busy.value = false
  }
}

async function submitMicropay() {
  const code = authCode.value.trim()
  authCode.value = ''
  if (!/^\d{18}$/.test(code)) {
    toast.warn('付款码应为 18 位数字，请重新扫描')
    return
  }
  busy.value = true
  progress.value = { phase: 'submitting', message: '正在向微信发起扣款…' }
  try {
    await applyQuickAdditions(order.value.id)
    await selectById(order.value.id)
    const res = await api.pay.create({ orderId: order.value.id, method: 'WX_MICROPAY', authCode: code })
    if (res.result === 'success') {
      progress.value = { phase: 'success', message: '支付成功' }
      toast.success(`收款成功 ¥${yuan(order.value.total_cent)}`)
      await refreshActive()
      await loadOpenOrders()
    } else if (res.result === 'waiting') {
      progress.value = { phase: 'waiting', message: res.message || '顾客支付中，等待确认…' }
    } else {
      progress.value = { phase: 'fail', message: res.message || '支付失败' }
      toast.error(res.message || '支付失败')
    }
  } catch (err) {
    progress.value = { phase: 'fail', message: err.message }
    toast.fromError(err, '支付失败：')
  } finally {
    busy.value = false
  }
}

async function queryRemote() {
  if (!activePayment.value) return
  busy.value = true
  try {
    const res = await api.pay.query({ transactionId: activePayment.value.id, remote: true })
    const state = res.remote?.trade_state || res.transaction?.trade_state
    toast.info(`微信侧订单状态：${state || '未知'}`)
    await refreshActive()
    await loadOpenOrders()
  } catch (err) {
    toast.fromError(err, '查询失败：')
  } finally {
    busy.value = false
  }
}

/** 模式B：收银员核对到账后人工确认（强制记录操作员） */
async function confirmManual() {
  if (!confirmChecked.value) {
    toast.warn('请先核对顾客到账后再确认')
    return
  }
  busy.value = true
  try {
    await api.pay.confirmManual({
      transactionId: activePayment.value?.id,
      orderId: order.value.id,
      operatorId: session.operator?.id
    })
    toast.success(`已确认收款 ¥${yuan(order.value.total_cent)}，操作员：${session.operatorName}`)
    confirmChecked.value = false
    await refreshActive()
    await loadOpenOrders()
    await printReceipt(order.value.id)
  } catch (err) {
    toast.fromError(err, '确认失败：')
  } finally {
    busy.value = false
  }
}

/** 现金收款（大排档高频） */
async function payCash() {
  busy.value = true
  try {
    await api.order.setStatus({
      id: order.value.id,
      status: 'PAID',
      operatorId: session.operator?.id
    })
    toast.success(`现金收款 ¥${yuan(order.value.total_cent)}`)
    await refreshActive()
    await loadOpenOrders()
    await printReceipt(order.value.id)
  } catch (err) {
    toast.fromError(err, '现金收款失败：')
  } finally {
    busy.value = false
  }
}

async function reverse() {
  if (!activePayment.value) return
  busy.value = true
  try {
    const res = await api.pay.reverse({ transactionId: activePayment.value.id, reason: '收银台撤销' })
    if (res.reversed) toast.success('已撤销该笔订单')
    else toast.warn(res.message || '未确认撤销结果，请核对微信账单')
    await refreshActive()
  } catch (err) {
    toast.fromError(err, '撤销失败：')
  } finally {
    busy.value = false
  }
}

async function printReceipt(orderId) {
  try {
    const res = await api.print.receipt({ orderId })
    // 主进程走 RAW 直连打印机；失败时会带回 content，则改用系统打印兜底
    if (res?.content) {
      await printTextDocument({ content: res.content, title: '顾客小票' })
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success('小票已打印')
    } else {
      toast.warn(res?.message || '打印未完成')
    }
  } catch (err) {
    toast.fromError(err, '打印失败：')
  }
}

// ─────────────────────────── 快捷收款 ───────────────────────────

function enableQuick() {
  quick.value.enabled = true
  quick.value.items = []
  active.value = null
  confirmChecked.value = false
  progress.value = null
}

function addQuickDish(dish) {
  const row = quick.value.items.find((i) => i.dishId === dish.id)
  if (row) row.qty += 1
  else quick.value.items.push({ dishId: dish.id, name: dish.name, price_cent: dish.price_cent, qty: 1 })
}

function changeQuickQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) quick.value.items = quick.value.items.filter((i) => i !== row)
}

/** 快捷收款：先开单，再立即按所选模式收款 */
async function quickCheckout(payMode) {
  if (!quick.value.items.length) {
    toast.warn('请先选择菜品')
    return
  }
  busy.value = true
  try {
    const created = await api.order.create({
      tableNo: quick.value.tableNo || null,
      items: quick.value.items.map((i) => ({ dishId: i.dishId, qty: i.qty }))
    })
    const orderId = created.order.id
    quick.value = { enabled: false, tableNo: '', items: [] }
    await loadOpenOrders()
    await selectById(orderId)
    if (payMode === 'cash') {
      await payCash()
    } else if (payMode === 'micropay') {
      mode.value = 'micropay'
      toast.info('已开单，请扫描顾客付款码')
      nextTick(() => scanInput.value?.focus())
    } else {
      mode.value = 'static'
      await createStaticCode()
    }
  } catch (err) {
    toast.fromError(err, '快捷收款失败：')
  } finally {
    busy.value = false
  }
}

// ─────────────────────────── 生命周期 ───────────────────────────

function onKeydown(e) {
  if (e.key === 'F1') {
    e.preventDefault()
    scanInput.value?.focus()
  }
}

onMounted(async () => {
  const [dishRes] = await Promise.all([api.menu.dishes({ onlyEnabled: true }), loadOpenOrders()])
  dishes.value = dishRes.rows

  const preset = Number(route.query.orderId)
  if (preset) {
    try {
      await selectById(preset)
    } catch {
      toast.warn('指定订单不存在，请在左侧选择')
    }
  }
  offProgress = api.on('payProgress', (payload) => {
    progress.value = { phase: payload.phase || 'waiting', message: payload.message }
    if (payload.phase === 'success') {
      refreshActive()
      loadOpenOrders()
    }
  })
  offOrderChanged = api.on('orderChanged', () => loadOpenOrders())
  window.addEventListener('keydown', onKeydown)
})

onUnmounted(() => {
  offProgress?.()
  offOrderChanged?.()
  window.removeEventListener('keydown', onKeydown)
})

// 切换订单时清掉上一单的二维码
watch(
  () => active.value?.order?.id,
  () => {
    qrDataUrl.value = ''
    qrText.value = ''
  }
)
</script>

<template>
  <div class="cashier">
    <!-- 左：待收款订单 -->
    <div class="panel left">
      <div class="row">
        <h3>待收款（{{ filteredOrders.length }}）</h3>
        <div class="grow"></div>
        <button class="btn sm" @click="loadOpenOrders">刷新</button>
      </div>

      <div class="table-filter">
        <button class="tbtn" :class="{ on: tableFilter === '' }" @click="tableFilter = ''">全部</button>
        <button
          v-for="t in TABLE_PRESETS"
          :key="t"
          class="tbtn"
          :class="{ on: tableFilter === t }"
          @click="tableFilter = tableFilter === t ? '' : t"
        >
          {{ t }}
        </button>
      </div>

      <div class="order-list">
        <button
          v-for="o in filteredOrders"
          :key="o.id"
          class="order-item"
          :class="{ active: active?.order?.id === o.id }"
          @click="selectOrder(o)"
        >
          <div class="row">
            <strong class="table-no">{{ o.table_no || '打包' }}</strong>
            <span class="mono small">{{ o.order_no }}</span>
            <div class="grow"></div>
            <strong class="mono amount">¥{{ yuan(o.total_cent) }}</strong>
          </div>
          <div class="muted small ellipsis">{{ o.items_summary || '—' }}</div>
        </button>
        <div v-if="!filteredOrders.length" class="muted small" style="padding: 20px; text-align: center">
          没有待收款订单
        </div>
      </div>

      <button class="btn block" :class="{ primary: quick.enabled }" @click="enableQuick">
        ＋ 快捷收款（临时加菜直接结账）
      </button>
    </div>

    <!-- 中：结算区 -->
    <div class="panel mid">
      <!-- 快捷收款 -->
      <template v-if="quick.enabled">
        <div class="row">
          <span class="tag orange">快捷收款</span>
          <input v-model="quickKeyword" class="search" placeholder="搜索菜名" />
          <div class="grow"></div>
          <div class="row">
            <span class="muted">桌号</span>
            <button
              v-for="t in TABLE_PRESETS.slice(0, 6)"
              :key="t"
              class="tbtn"
              :class="{ on: quick.tableNo === t }"
              @click="quick.tableNo = quick.tableNo === t ? '' : t"
            >
              {{ t }}
            </button>
            <button class="btn sm" :class="{ primary: quick.tableNo === '' }" @click="quick.tableNo = ''">
              打包
            </button>
          </div>
        </div>
        <div class="quick-grid">
          <button v-for="d in quickDishes" :key="d.id" class="dish" @click="addQuickDish(d)">
            <span class="dish-name">{{ d.name }}</span>
            <span class="dish-price">¥{{ yuan(d.price_cent) }}</span>
          </button>
        </div>
        <div class="quick-cart">
          <div v-if="!quick.items.length" class="muted small">点击上方菜品加入</div>
          <div v-for="row in quick.items" :key="row.dishId" class="qrow">
            <span class="grow">{{ row.name }}</span>
            <button class="btn sm" @click="changeQuickQty(row, -1)">－</button>
            <strong>{{ row.qty }}</strong>
            <button class="btn sm" @click="changeQuickQty(row, 1)">＋</button>
            <span class="mono" style="width: 68px; text-align: right">{{ yuan(row.price_cent * row.qty) }}</span>
          </div>
        </div>
        <div class="foot">
          <div class="row">
            <span class="muted">应收</span>
            <strong class="total">¥{{ yuan(quickTotal) }}</strong>
            <div class="grow"></div>
            <button class="btn" @click="quick.enabled = false">取消</button>
          </div>
          <div class="row">
            <button class="btn primary grow" :disabled="busy || !quick.items.length" @click="quickCheckout('static')">
              出静态码
            </button>
            <button class="btn grow" :disabled="busy || !quick.items.length" @click="quickCheckout('micropay')">
              扫付款码
            </button>
            <button class="btn grow" :disabled="busy || !quick.items.length" @click="quickCheckout('cash')">
              现金收款
            </button>
          </div>
        </div>
      </template>

      <!-- 常规结算 -->
      <template v-else-if="order">
        <div class="row">
          <strong class="big-table">{{ order.table_no || '打包' }}</strong>
          <span class="mono">{{ order.order_no }}</span>
          <span class="tag" :class="order.status === 'PENDING' ? 'orange' : 'green'">
            {{ order.status === 'PENDING' ? '待收款' : '已收款' }}
          </span>
          <div class="grow"></div>
          <button class="btn sm" @click="printReceipt(order.id)">补打小票</button>
        </div>

        <table class="grid">
          <thead>
            <tr>
              <th>菜品</th>
              <th style="width: 60px">数量</th>
              <th style="width: 80px">小计</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="it in items" :key="it.id">
              <td>
                {{ it.dish_name }}
                <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
              </td>
              <td>{{ it.qty }}</td>
              <td class="mono">{{ yuan(it.amount_cent) }}</td>
            </tr>
          </tbody>
        </table>

        <div class="row foot">
          <span class="muted">应收</span>
          <strong class="total">¥{{ yuan(payableTotal) }}</strong>
          <div class="grow"></div>
          <span v-if="payments.length" class="muted small">
            最近流水：{{ payments[0].method }} · {{ payments[0].status }}
          </span>
        </div>
      </template>

      <div v-else class="muted" style="padding: 40px; text-align: center">
        请在左侧选择一张待收款订单，或使用快捷收款
      </div>
    </div>

    <!-- 右：收款方式 -->
    <div class="panel right">
      <h3>收款</h3>

      <template v-if="order || quick.enabled">
        <div class="tabs">
          <button class="btn sm" :class="{ primary: mode === 'static' }" @click="mode = 'static'">
            静态码（主扫）
          </button>
          <button class="btn sm" :class="{ primary: mode === 'micropay' }" @click="mode = 'micropay'">
            付款码（被扫）
          </button>
        </div>

        <div v-if="!availability.ready && !availability.mock" class="alert">
          微信支付未配置完整：{{ (availability.problems || []).join('、') }}
        </div>
        <div v-else-if="availability.mock" class="alert ok">模拟模式：不会产生真实扣款</div>

        <div v-if="order && order.status !== 'PENDING'" class="alert ok">
          该单已完成收款（{{ order.pay_method }}），无需重复操作
        </div>

        <!-- 模式B：静态码 -->
        <template v-if="mode === 'static'">
          <div class="qr-box" :class="{ dim: order && order.status !== 'PENDING' }">
            <img v-if="qrDataUrl" :src="qrDataUrl" alt="收款二维码" />
            <div v-else class="qr-placeholder muted">
              尚未生成收款码<br />点击下方按钮按订单金额出码
            </div>
          </div>
          <div v-if="qrText" class="mono tiny muted">{{ qrText }}</div>

          <div class="row">
            <button
              class="btn"
              :disabled="busy || (order && order.status !== 'PENDING')"
              @click="createStaticCode"
            >
              {{ qrDataUrl ? '重新出码' : '生成收款码' }}
            </button>
            <button class="btn" :disabled="busy || !activePayment" @click="queryRemote">查询到账</button>
          </div>

          <label class="check">
            <input v-model="confirmChecked" type="checkbox" />
            <span>
              我已核对微信收款到账，金额
              <strong>¥{{ yuan(payableTotal) }}</strong> 一致
            </span>
          </label>
          <button
            class="btn primary block"
            :disabled="busy || !confirmChecked || !activePayment"
            @click="confirmManual"
          >
            确认收款（操作员：{{ session.operatorName }}）
          </button>
        </template>

        <!-- 模式A：付款码 -->
        <template v-else>
          <div class="field">
            <label>顾客付款码（F1 聚焦）</label>
            <input
              ref="scanInput"
              v-model="authCode"
              class="ime-off big"
              placeholder="用扫码枪扫描顾客微信付款码"
              @keyup.enter="submitMicropay"
            />
          </div>
          <button
            class="btn primary block"
            :disabled="busy || (order && order.status !== 'PENDING')"
            @click="submitMicropay"
          >
            发起扣款 ¥{{ yuan(payableTotal) }}
          </button>

          <div v-if="progress" class="progress" :class="progress.phase">
            <strong>{{ progress.message }}</strong>
            <div v-if="progress.phase === 'waiting'" class="muted small">
              主进程将以 3 秒间隔、最长 45 秒主动查询支付结果（自动轮询在下一阶段接入）
            </div>
          </div>

          <button class="btn danger block" :disabled="busy || !activePayment" @click="reverse">
            撤销该笔订单
          </button>
        </template>

        <button
          class="btn block"
          :disabled="busy || (order && order.status !== 'PENDING')"
          @click="payCash"
        >
          现金收款 ¥{{ yuan(payableTotal) }}
        </button>
      </template>

      <div v-else class="muted small">选择订单后可收款</div>
    </div>
  </div>
</template>

<style scoped>
.cashier {
  display: grid;
  grid-template-columns: 300px 1fr 340px;
  gap: 12px;
  height: 100%;
}
.panel {
  padding: 12px;
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
}
h3 {
  margin: 0;
  font-size: 15px;
}
.left {
  min-width: 0;
}
.table-filter {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.tbtn {
  min-width: 30px;
  height: 28px;
  padding: 0 6px;
  border: 1px solid var(--c-border);
  background: #fff;
  border-radius: var(--radius);
  font-weight: 600;
  font-size: 13px;
}
.tbtn.on {
  background: var(--c-primary);
  border-color: var(--c-primary);
  color: #fff;
}
.order-list {
  flex: 1;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-height: 0;
}
.order-item {
  text-align: left;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: #fff;
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 3px;
}
.order-item:hover {
  border-color: var(--c-primary);
}
.order-item.active {
  border-color: var(--c-primary);
  background: var(--c-primary-dim);
}
.table-no,
.big-table {
  color: var(--c-primary);
  font-size: 16px;
}
.big-table {
  font-size: 22px;
}
.amount {
  color: var(--c-danger);
  font-size: 15px;
}
.ellipsis {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.mid {
  overflow: auto;
}
.quick-grid {
  flex: 1;
  min-height: 0;
  overflow: auto;
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(112px, 1fr));
  gap: 8px;
  align-content: start;
}
.dish {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 8px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: #fff;
  text-align: left;
}
.dish:hover {
  border-color: var(--c-primary);
}
.dish-name {
  font-weight: 600;
}
.dish-price {
  color: var(--c-danger);
  font-size: 13px;
}
.quick-cart {
  border-top: 1px solid var(--c-border);
  padding-top: 8px;
  max-height: 180px;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.qrow {
  display: flex;
  align-items: center;
  gap: 6px;
}
.foot {
  border-top: 1px solid var(--c-border);
  padding-top: 10px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.total {
  font-size: 26px;
  color: var(--c-danger);
}
.search {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 6px 10px;
  width: 160px;
}
.right {
  overflow: auto;
}
.tabs {
  display: flex;
  gap: 8px;
}
.qr-box {
  display: grid;
  place-items: center;
  min-height: 240px;
  border: 1px dashed var(--c-border);
  border-radius: var(--radius);
  background: #fafbfc;
}
.qr-box.dim {
  opacity: 0.4;
}
.qr-box img {
  width: 220px;
  height: 220px;
}
.qr-placeholder {
  text-align: center;
  font-size: 13px;
  line-height: 1.8;
}
.check {
  display: flex;
  gap: 8px;
  align-items: flex-start;
  background: #fdf3e3;
  padding: 10px;
  border-radius: var(--radius);
  font-size: 13px;
  color: var(--c-warn);
}
.big {
  font-size: 18px;
  letter-spacing: 2px;
  padding: 10px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  width: 100%;
}
.progress {
  padding: 10px;
  border-radius: var(--radius);
  background: #eef1f5;
  font-size: 13px;
}
.progress.success {
  background: #e6f6ee;
  color: var(--c-success);
}
.progress.fail {
  background: #fdecea;
  color: var(--c-danger);
}
.progress.waiting {
  background: #fdf3e3;
  color: var(--c-warn);
}
.alert {
  padding: 8px 10px;
  border-radius: var(--radius);
  background: #fdf3e3;
  color: var(--c-warn);
  font-size: 13px;
}
.alert.ok {
  background: #e6f6ee;
  color: var(--c-success);
}
.block {
  width: 100%;
  padding: 10px;
}
.small {
  font-size: 12px;
}
.tiny {
  font-size: 11px;
  word-break: break-all;
}
</style>

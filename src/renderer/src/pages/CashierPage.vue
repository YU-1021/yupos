<script setup>
/**
 * 收银页（只做收款）。
 *
 * 与旧版的区别：
 *   · 订单明细复用 OrderDetailPanel/CartPanel，不再自己拼一遍清单与金额算法
 *   · 快捷收款保留但收敛为「新单收款」：菜单 + 购物车 + 收款按钮同屏，
 *     适合打包带走的一步到位，但仍会先落库开单再收款（不会"收了钱库里没菜"）
 *   · 左侧待收款列表 + 桌号筛选，点一行即选中结算
 */
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import QRCode from 'qrcode'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { useKitchen } from '../composables/useKitchen.js'
import OrderDetailPanel from '../components/order/OrderDetailPanel.vue'
import CartPanel from '../components/order/CartPanel.vue'
import MenuBrowser from '../components/order/MenuBrowser.vue'
import OpenOrderList from '../components/order/OpenOrderList.vue'
import { printTextDocuments } from '../utils/printWindow.js'

const route = useRoute()
const session = useSessionStore()
const toast = useToastStore()
const kitchen = useKitchen()
const { tickets: kitchenTickets, failedCount: kitchenFailed, busyLabel: kitchenBusy } = kitchen

const openOrders = ref([])
const detail = ref(null)
const mode = ref('static')
const authCode = ref('')
const busy = ref(false)
const progress = ref(null)
const confirmChecked = ref(false)
const qrDataUrl = ref('')
const qrText = ref('')
const scanInput = ref(null)

/** 新单收款（快捷） */
const quick = ref(false)
const quickRows = ref([])
const quickTable = ref('')
let quickKey = 0

const TABLE_PRESETS = Array.from({ length: 12 }, (_, i) => String(i + 1))

const order = computed(() => detail.value?.order || null)
const payments = computed(() => detail.value?.payments || [])
const activePayment = computed(
  () => payments.value.find((p) => ['INIT', 'WAITING'].includes(p.status)) || payments.value[0] || null
)
const availability = computed(() => session.appInfo?.pay || {})
const isPending = computed(() => order.value?.status === 'PENDING')

const quickTotal = computed(() => quickRows.value.reduce((s, r) => s + r.price_cent * r.qty, 0))
/** 当前应收：选中订单用服务端汇总；新单用本地合计 */
const payableTotal = computed(() =>
  quick.value ? quickTotal.value : Number(detail.value?.summary?.total_cent || 0)
)

let offProgress = null
let offOrderChanged = null

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

// ─────────────────────────── 数据 ───────────────────────────

async function loadOpenOrders() {
  const res = await api.order.openList({})
  openOrders.value = res.rows
  // 选中的单若已结账，刷新一次拿到最新状态（页面会切成"已收款"）
  if (detail.value && !res.rows.some((r) => r.id === detail.value.order.id)) {
    await refreshActive()
  }
}

async function refreshActive() {
  if (!detail.value) return
  detail.value = await api.order.detail(detail.value.order.id)
  await kitchen.loadTickets(detail.value.order.id)
  const waiting = activePayment.value
  if (waiting?.code_url) await renderQr(waiting.code_url)
  else {
    qrDataUrl.value = ''
    qrText.value = ''
  }
}

async function selectOrder(row) {
  quick.value = false
  confirmChecked.value = false
  progress.value = null
  detail.value = await api.order.detail(row.id)
  await kitchen.loadTickets(row.id)
  await refreshActive()
  nextTick(() => scanInput.value?.focus())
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

// ─────────────────────────── 新单收款（快捷） ───────────────────────────

function startQuick() {
  quick.value = true
  quickRows.value = []
  quickTable.value = ''
  detail.value = null
  confirmChecked.value = false
  progress.value = null
  qrDataUrl.value = ''
  qrText.value = ''
}

function quickPick(dish) {
  const hit = quickRows.value.find((r) => !r.isCustom && r.dishId === dish.id)
  if (hit) hit.qty += 1
  else
    quickRows.value.push({
      key: ++quickKey,
      dishId: dish.id,
      name: dish.name,
      price_cent: dish.price_cent,
      qty: 1,
      remark: '',
      isCustom: false
    })
}

function quickChangeQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) quickRows.value = quickRows.value.filter((r) => r !== row)
}

/** 新单必须先落库再收款，避免"收了钱库里没菜" */
async function ensureOrder() {
  if (detail.value && !quick.value) return detail.value.order.id
  if (!quickRows.value.length) {
    toast.warn('请先选择菜品')
    return null
  }
  const created = await api.order.create({
    tableNo: quickTable.value || null,
    items: quickRows.value.map((r) => ({ dishId: r.dishId, qty: r.qty, remark: r.remark || null }))
  })
  quick.value = false
  quickRows.value = []
  await loadOpenOrders()
  detail.value = created
  await kitchen.loadTickets(created.order.id)
  return created.order.id
}

// ─────────────────────────── 收款动作 ───────────────────────────

async function createStaticCode() {
  busy.value = true
  try {
    const orderId = await ensureOrder()
    if (!orderId) return
    const res = await api.pay.create({ orderId, method: 'WX_STATIC_MANUAL', operatorId: session.operator?.id })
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
    const orderId = await ensureOrder()
    if (!orderId) {
      progress.value = null
      return
    }
    const res = await api.pay.create({
      orderId,
      method: 'WX_MICROPAY',
      authCode: code,
      operatorId: session.operator?.id
    })
    if (res.result === 'success') {
      progress.value = { phase: 'success', message: '支付成功' }
      toast.success('收款成功')
      await refreshActive()
      await loadOpenOrders()
      await printReceipt(orderId)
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
    toast.info(`微信侧订单状态：${res.remote?.trade_state || res.transaction?.trade_state || '未知'}`)
    await refreshActive()
    await loadOpenOrders()
  } catch (err) {
    toast.fromError(err, '查询失败：')
  } finally {
    busy.value = false
  }
}

/** 静态码：收银员核对到账后人工确认（强制记录操作员） */
async function confirmManual() {
  if (!confirmChecked.value) {
    toast.warn('请先核对顾客到账后再确认')
    return
  }
  busy.value = true
  try {
    const orderId = await ensureOrder()
    if (!orderId) return
    if (!activePayment.value) {
      toast.warn('还没有生成收款码，请先出码')
      return
    }
    const res = await api.pay.confirmManual({
      transactionId: activePayment.value.id,
      orderId,
      operatorId: session.operator?.id
    })
    toast.success(`已确认收款 ¥${yuan(res.order.total_cent)}，操作员：${session.operatorName}`)
    confirmChecked.value = false
    await refreshActive()
    await loadOpenOrders()
    await printReceipt(orderId)
  } catch (err) {
    toast.fromError(err, '确认失败：')
  } finally {
    busy.value = false
  }
}

async function payCash() {
  busy.value = true
  try {
    const orderId = await ensureOrder()
    if (!orderId) return
    await api.order.setStatus({ id: orderId, status: 'PAID', operatorId: session.operator?.id })
    toast.success('现金收款完成')
    await refreshActive()
    await loadOpenOrders()
    await printReceipt(orderId)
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
    const res = await api.pay.reverse({
      transactionId: activePayment.value.id,
      reason: '收银台撤销',
      operatorId: session.operator?.id
    })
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
  const id = orderId || order.value?.id
  if (!id) return
  try {
    const res = await api.print.receipt({ orderId: id, operatorId: session.operator?.id })
    if (res?.content) {
      await printTextDocuments([{ content: res.content, title: '顾客小票' }])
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

/** 打出菜单（不含价格，给顾客核对）；加菜单只在点单页打 */
async function printSlip(slipType) {
  if (!order.value) return
  if (slipType === 'ADD') {
    toast.info('加菜单请到点单页打印（收银台只打出菜单与顾客小票）')
    return
  }
  try {
    const res = await api.print.orderSlip({
      orderId: order.value.id,
      slipType: 'ORDER',
      operatorId: session.operator?.id
    })
    if (res?.skipped) {
      toast.info(res.message || '本单暂无有效菜品')
      return
    }
    if (res?.content && res?.fallback) {
      await printTextDocuments([{ content: res.content, title: '出菜单' }])
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success(`出菜单已打印（${res.itemCount || 0} 件，不含价格）`)
    } else {
      toast.warn(res?.message || '出菜单打印未完成')
    }
  } catch (err) {
    toast.fromError(err, '出菜单打印失败：')
  }
}

async function sendKitchen() {
  if (!order.value) return
  busy.value = true
  try {
    await kitchen.sendKitchen({ orderId: order.value.id, label: '厨房单', operatorId: session.operator?.id })
    await refreshActive()
  } finally {
    busy.value = false
  }
}

function onKeydown(e) {
  if (e.key === 'F1') {
    e.preventDefault()
    scanInput.value?.focus()
  }
}

onMounted(async () => {
  await loadOpenOrders()
  const preset = Number(route.query.orderId)
  if (preset) {
    try {
      const row = openOrders.value.find((r) => r.id === preset)
      if (row) await selectOrder(row)
      else {
        detail.value = await api.order.detail(preset)
        await kitchen.loadTickets(preset)
      }
    } catch {
      toast.warn('指定订单不可收款（可能已结账或作废）')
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
</script>

<template>
  <div class="cashier">
    <!-- 左：待收款 -->
    <div class="panel column left">
      <OpenOrderList
        :orders="openOrders"
        :active-id="order?.id"
        show-table-filter
        :table-presets="TABLE_PRESETS"
        @pick="selectOrder"
        @refresh="loadOpenOrders"
      />
      <button class="btn block" :class="{ primary: quick }" @click="startQuick">
        ＋ 新单收款（打包/带走）
      </button>
    </div>

    <!-- 中：订单详情 或 新单选菜 -->
    <div class="panel column mid">
      <template v-if="quick">
        <div class="row wrap">
          <strong class="small">新单收款</strong>
          <span class="muted small">先选菜，收款时自动开单留底</span>
          <div class="grow"></div>
          <span class="muted small">桌号</span>
          <button
            v-for="t in TABLE_PRESETS.slice(0, 6)"
            :key="t"
            class="tbtn"
            :class="{ on: quickTable === t }"
            @click="quickTable = quickTable === t ? '' : t"
          >{{ t }}</button>
          <button class="btn sm" :class="{ primary: quickTable === '' }" @click="quickTable = ''">打包</button>
          <button class="btn sm" @click="quick = false">取消</button>
        </div>

        <div class="quick-body">
          <MenuBrowser class="quick-menu" @pick="quickPick" />
          <CartPanel
            class="quick-cart"
            mode="draft"
            :draft-rows="quickRows"
            @change-qty="quickChangeQty"
            @remove-draft="quickChangeQty($event, -$event.qty)"
          />
        </div>
      </template>

      <OrderDetailPanel
        v-else-if="detail"
        :detail="detail"
        view="cashier"
        :tickets="kitchenTickets"
        :failed-tickets="kitchenFailed"
        :printing-label="kitchenBusy"
        :busy="busy"
        @void-item="() => toast.info('退菜请到点单页的订单详情处理')"
        @unvoid-item="() => {}"
        @save-item-remark="() => {}"
        @send-kitchen="sendKitchen"
        @reprint-ticket="(t) => kitchen.reprint(t, session.operator?.id)"
        @add-dish="() => toast.info('加菜请到点单页：收银台只负责收款')"
        @go-cashier="() => scanInput?.focus()"
        @print-receipt="() => printReceipt()"
        @print-slip="printSlip"
      />

      <div v-else class="muted empty">
        请在左侧选择一张待收款订单，或点「新单收款」直接开单收钱
      </div>
    </div>

    <!-- 右：收款 -->
    <div class="panel column right">
      <h3>收款</h3>

      <template v-if="order || quick">
        <div class="tabs">
          <button class="btn sm" :class="{ primary: mode === 'static' }" @click="mode = 'static'">
            静态码（主扫）
          </button>
          <button class="btn sm" :class="{ primary: mode === 'micropay' }" @click="mode = 'micropay'">
            付款码（被扫）
          </button>
        </div>

        <div v-if="!availability.ready && !availability.mock" class="alert">
          微信支付未配置：{{ (availability.problems || []).join('、') }}
        </div>
        <div v-else-if="availability.mock" class="alert ok">模拟模式：不会产生真实扣款</div>

        <div class="row amount-row">
          <span class="muted">应收</span>
          <strong class="total">¥{{ yuan(payableTotal) }}</strong>
        </div>

        <div v-if="order && !isPending" class="alert ok">
          该单已收款（{{ order.pay_method }}），无需重复操作
        </div>

        <!-- 静态码 -->
        <template v-if="mode === 'static'">
          <div class="qr-box" :class="{ dim: order && !isPending }">
            <img v-if="qrDataUrl" :src="qrDataUrl" alt="收款二维码" />
            <div v-else class="qr-placeholder muted">
              尚未生成收款码<br />按应收金额出码
            </div>
          </div>
          <div v-if="qrText" class="mono tiny muted">{{ qrText }}</div>
          <div class="row">
            <button class="btn" :disabled="busy || (order && !isPending)" @click="createStaticCode">
              {{ qrDataUrl ? '重新出码' : '生成收款码' }}
            </button>
            <button class="btn" :disabled="busy || !activePayment" @click="queryRemote">查询到账</button>
          </div>
          <label class="check">
            <input v-model="confirmChecked" type="checkbox" />
            <span>我已核对微信到账，金额 <strong>¥{{ yuan(payableTotal) }}</strong> 一致</span>
          </label>
          <button
            class="btn primary block"
            :disabled="busy || !confirmChecked || !activePayment"
            @click="confirmManual"
          >
            确认收款（{{ session.operatorName }}）
          </button>
        </template>

        <!-- 付款码 -->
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
          <button class="btn primary block" :disabled="busy || (order && !isPending)" @click="submitMicropay">
            发起扣款 ¥{{ yuan(payableTotal) }}
          </button>
          <div v-if="progress" class="progress" :class="progress.phase">
            <strong>{{ progress.message }}</strong>
            <div v-if="progress.phase === 'waiting'" class="muted small">
              主进程按 3 秒间隔、最长 45 秒主动查询支付结果
            </div>
          </div>
          <button class="btn danger block" :disabled="busy || !activePayment" @click="reverse">
            撤销该笔订单
          </button>
        </template>

        <button class="btn block" :disabled="busy || (order && !isPending)" @click="payCash">
          现金收款 ¥{{ yuan(payableTotal) }}
        </button>
      </template>

      <div v-else class="muted small">选择订单或开启新单后可收款</div>
    </div>
  </div>
</template>

<style scoped>
.cashier {
  display: grid;
  grid-template-columns: 300px 1fr 340px;
  gap: var(--sp-3);
  height: 100%;
}
/* 三列都用全局 .panel 外观，这里只加"列"行为，
   避免每个页面各写一套面板内边距（这正是过去界面不统一的根源） */
.column {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  min-height: 0;
}
.left {
  min-width: 0;
}
.mid {
  overflow: hidden;
}
.quick-body {
  flex: 1;
  min-height: 0;
  display: grid;
  grid-template-columns: 1fr 300px;
  gap: var(--sp-3);
}
.quick-menu,
.quick-cart {
  min-height: 0;
}
.empty {
  padding: 40px;
  text-align: center;
}
.wrap {
  flex-wrap: wrap;
}
.tabs {
  display: flex;
  gap: var(--sp-2);
}
.amount-row {
  align-items: baseline;
}
.total {
  font-size: 26px;
  color: var(--c-danger);
}
.qr-box {
  display: grid;
  place-items: center;
  min-height: 210px;
  border: 1px dashed var(--c-border);
  border-radius: var(--radius);
  background: var(--c-subtle);
}
.qr-box.dim {
  opacity: 0.4;
}
.qr-box img {
  width: 200px;
  height: 200px;
}
.qr-placeholder {
  text-align: center;
  font-size: 13px;
  line-height: 1.8;
}
.check {
  display: flex;
  gap: var(--sp-2);
  align-items: flex-start;
  background: var(--c-warn-dim);
  padding: var(--sp-3);
  border-radius: var(--radius);
  font-size: 13px;
  color: var(--c-warn);
}
.big {
  font-size: 18px;
  letter-spacing: 2px;
  padding: var(--sp-3);
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  width: 100%;
}
.progress {
  padding: var(--sp-3);
  border-radius: var(--radius);
  background: var(--c-subtle);
  font-size: 13px;
}
.progress.success {
  background: var(--c-success-dim);
  color: var(--c-success);
}
.progress.fail {
  background: var(--c-danger-dim);
  color: var(--c-danger);
}
.progress.waiting {
  background: var(--c-warn-dim);
  color: var(--c-warn);
}
.alert {
  padding: var(--sp-2) var(--sp-3);
  border-radius: var(--radius);
  background: var(--c-warn-dim);
  color: var(--c-warn);
  font-size: 13px;
}
.alert.ok {
  background: var(--c-success-dim);
  color: var(--c-success);
}
.tbtn {
  min-width: 30px;
  height: 28px;
  padding: 0 var(--sp-2);
  border: 1px solid var(--c-border);
  background: var(--c-panel);
  border-radius: var(--radius);
  font-weight: 600;
  font-size: 13px;
}
.tbtn.on {
  background: var(--c-primary);
  border-color: var(--c-primary);
  color: var(--c-panel);
}
.tiny {
  font-size: var(--fs-xs);
  word-break: break-all;
}
</style>

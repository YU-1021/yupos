<script setup>
/**
 * 收款页：两种模式集中在此，避免收银员在多个界面间跳转。
 *
 *  模式A 付款码（被扫）：扫码枪读顾客付款码 → micropay → 结果提示
 *  模式B 静态码（主扫）：本机展示收款二维码 → 收银员核对到账 → 人工确认
 *
 * 说明：本阶段主进程已完成出码与人工确认；付款码的 3s×45s 轮询在下一阶段接入，
 * 界面已按最终交互设计（进度区 + 超时提示），届时无需改动。
 */
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import QRCode from 'qrcode'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

const orderId = Number(route.params.orderId)
const detail = ref(null)
const status = ref(null)
const mode = ref('static')
const authCode = ref('')
const busy = ref(false)
const progress = ref(null)
const confirmChecked = ref(false)
const qrDataUrl = ref('')
const qrText = ref('')

let offProgress = null

const order = computed(() => detail.value?.order || status.value?.order || null)
const items = computed(() => detail.value?.items || [])
const payments = computed(() => status.value?.payments || [])
const activePayment = computed(
  () => payments.value.find((p) => ['INIT', 'WAITING'].includes(p.status)) || payments.value[0] || null
)
const availability = computed(() => status.value?.availability || session.appInfo?.pay || {})

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

async function load() {
  detail.value = await api.order.detail(orderId)
  status.value = await api.pay.status(orderId)
  if (activePayment.value?.code_url) await renderQr(activePayment.value.code_url)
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

/** 模式B：出码（若已有进行中的码则复用） */
async function createStaticCode() {
  busy.value = true
  try {
    const res = await api.pay.create({ orderId, method: 'WX_STATIC_MANUAL' })
    if (res.codeUrl) await renderQr(res.codeUrl)
    await load()
    toast.success('收款码已生成，请提示顾客扫码并输入金额')
  } catch (err) {
    toast.fromError(err, '出码失败：')
  } finally {
    busy.value = false
  }
}

/** 模式A：付款码被扫 */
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
    const res = await api.pay.create({ orderId, method: 'WX_MICROPAY', authCode: code })
    if (res.result === 'success') {
      toast.success('支付成功')
      progress.value = { phase: 'success', message: '支付成功' }
      await load()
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

/** 主动查询一次（用于轮询未接入时的临时确认手段） */
async function queryRemote() {
  if (!activePayment.value) return
  busy.value = true
  try {
    const res = await api.pay.query({ transactionId: activePayment.value.id, remote: true })
    const state = res.remote?.trade_state || res.transaction?.trade_state
    toast.info(`微信侧订单状态：${state || '未知'}`)
    await load()
  } catch (err) {
    toast.fromError(err, '查询失败：')
  } finally {
    busy.value = false
  }
}

/** 模式B：人工确认收款（强制核对 + 记录操作员） */
async function confirmManual() {
  if (!confirmChecked.value) {
    toast.warn('请先核对顾客到账后再确认')
    return
  }
  if (!session.operator) {
    toast.warn('请先登录操作员')
    return
  }
  busy.value = true
  try {
    const res = await api.pay.confirmManual({
      transactionId: activePayment.value?.id,
      orderId,
      operatorId: session.operator.id
    })
    toast.success(`已确认收款，操作员：${session.operator.name}`)
    confirmChecked.value = false
    await load()
  } catch (err) {
    toast.fromError(err, '确认失败：')
  } finally {
    busy.value = false
  }
}

/** 撤销（付款码超时兜底；缺证书时按配置降级为人工处理） */
async function reverse() {
  if (!activePayment.value) return
  busy.value = true
  try {
    const res = await api.pay.reverse({ transactionId: activePayment.value.id, reason: '收银台撤销' })
    if (res.reversed) toast.success('已撤销该笔订单')
    else toast.warn(res.message || '未确认撤销结果，请核对微信账单')
    await load()
  } catch (err) {
    toast.fromError(err, '撤销失败：')
  } finally {
    busy.value = false
  }
}

onMounted(async () => {
  await load()
  offProgress = api.on('payProgress', (payload) => {
    progress.value = { phase: payload.phase || 'waiting', message: payload.message }
    if (payload.phase === 'success') load()
  })
})

onUnmounted(() => offProgress?.())
</script>

<template>
  <div v-if="order" class="pay">
    <div class="panel head">
      <div>
        <div class="muted">订单号</div>
        <div class="mono strong">{{ order.order_no }}</div>
      </div>
      <div>
        <div class="muted">桌号</div>
        <div class="strong">{{ order.table_no || '—' }}</div>
      </div>
      <div>
        <div class="muted">状态</div>
        <div class="strong">{{ status?.statusText || order.status }}</div>
      </div>
      <div class="amount">
        <div class="muted">应收</div>
        <div class="amount-value">¥{{ yuan(order.total_cent) }}</div>
      </div>
      <div class="grow"></div>
      <button class="btn sm" @click="router.push({ name: 'orders' })">返回订单</button>
    </div>

    <div class="cols">
      <div class="panel">
        <h3>订单明细</h3>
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

        <h3 style="margin-top: 16px">支付流水</h3>
        <table class="grid">
          <thead>
            <tr>
              <th>方式</th>
              <th>状态</th>
              <th>金额</th>
              <th>时间</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in payments" :key="p.id">
              <td>{{ p.method }}</td>
              <td>
                <span class="tag" :class="p.status === 'SUCCESS' ? 'green' : p.status === 'WAITING' ? 'orange' : 'red'">
                  {{ p.status }}
                </span>
                <div v-if="p.err_code_des" class="muted small">{{ p.err_code_des }}</div>
              </td>
              <td class="mono">{{ yuan(p.amount_cent) }}</td>
              <td class="muted small">{{ p.created_at }}</td>
            </tr>
            <tr v-if="!payments.length">
              <td colspan="4" class="muted" style="text-align: center">尚无支付流水</td>
            </tr>
          </tbody>
        </table>
      </div>

      <div class="panel collect">
        <h3>收款</h3>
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
        <div v-if="availability.mock" class="alert ok">
          当前为模拟模式：付款码尾号 0/6 直接成功，1/2 先 USERPAYING 后成功，3 余额不足，4 一直支付中，5 系统错误。
        </div>

        <div v-if="order.status !== 'PENDING'" class="alert ok">
          该订单已完成收款（{{ order.pay_method }}），无需再次操作。
        </div>

        <!-- 模式B -->
        <template v-else-if="mode === 'static'">
          <div class="qr-box">
            <img v-if="qrDataUrl" :src="qrDataUrl" alt="收款二维码" />
            <div v-else class="qr-placeholder muted">
              尚未生成收款码<br />
              点击下方按钮按订单金额出码
            </div>
          </div>
          <div v-if="qrText" class="mono tiny muted">{{ qrText }}</div>

          <div class="row">
            <button class="btn" :disabled="busy" @click="createStaticCode">
              {{ qrDataUrl ? '重新出码' : '生成收款码' }}
            </button>
            <button class="btn" :disabled="busy || !activePayment" @click="queryRemote">查询到账</button>
          </div>

          <label class="check">
            <input v-model="confirmChecked" type="checkbox" />
            <span>我已核对微信收款到账，金额 <strong>¥{{ yuan(order.total_cent) }}</strong> 一致</span>
          </label>
          <button class="btn primary block" :disabled="busy || !confirmChecked || !activePayment" @click="confirmManual">
            确认收款（记录操作员：{{ session.operatorName }}）
          </button>
        </template>

        <!-- 模式A -->
        <template v-else>
          <div class="field">
            <label>顾客付款码</label>
            <input
              v-model="authCode"
              class="ime-off big"
              placeholder="用扫码枪扫描顾客微信付款码"
              @keyup.enter="submitMicropay"
            />
          </div>
          <button class="btn primary block" :disabled="busy" @click="submitMicropay">
            发起扣款
          </button>

          <div v-if="progress" class="progress" :class="progress.phase">
            <strong>{{ progress.message }}</strong>
            <div v-if="progress.phase === 'waiting'" class="muted small">
              主进程将以 3 秒间隔、最长 45 秒主动查询支付结果（下一阶段接入自动轮询）
            </div>
          </div>

          <button class="btn danger block" :disabled="busy || !activePayment" @click="reverse">
            撤销该笔订单
          </button>
        </template>
      </div>
    </div>
  </div>
  <div v-else class="muted" style="padding: 40px; text-align: center">加载中…</div>
</template>

<style scoped>
.pay {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.head {
  padding: 12px 16px;
  display: flex;
  align-items: center;
  gap: 24px;
}
.strong {
  font-weight: 600;
  font-size: 16px;
}
.amount-value {
  font-size: 28px;
  font-weight: 700;
  color: var(--c-danger);
}
.cols {
  display: grid;
  grid-template-columns: 1fr 380px;
  gap: 12px;
}
.panel {
  padding: 16px;
}
h3 {
  margin: 0 0 10px;
  font-size: 15px;
}
.collect {
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.tabs {
  display: flex;
  gap: 8px;
}
.qr-box {
  display: grid;
  place-items: center;
  min-height: 260px;
  border: 1px dashed var(--c-border);
  border-radius: var(--radius);
  background: #fafbfc;
}
.qr-box img {
  width: 240px;
  height: 240px;
}
.qr-placeholder {
  text-align: center;
  font-size: 13px;
  line-height: 1.8;
}
.tiny {
  font-size: 11px;
  word-break: break-all;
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
.small {
  font-size: 12px;
}
.block {
  width: 100%;
  padding: 10px;
}
</style>

<script setup>
/**
 * 订单管理：按日期查询、查看明细、重打小票、作废。
 * 收款统一在「收银」模块完成，本页只提供跳转入口，避免两处都能收钱导致对账口径不一致。
 */
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { printTextDocument } from '../utils/printWindow.js'

const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

const dateFrom = ref(new Date().toISOString().slice(0, 10))
const dateTo = ref(dateFrom.value)
const status = ref('ALL')
const keyword = ref('')
const rows = ref([])
const total = ref(0)
const busy = ref(false)
const detail = ref(null)
const cancelReason = ref('')

const statusOptions = [
  { value: 'ALL', label: '全部' },
  { value: 'PENDING', label: '待支付' },
  { value: 'PAID', label: '已支付' },
  { value: 'MAKING', label: '制作中' },
  { value: 'DONE', label: '已完成' },
  { value: 'CANCELLED', label: '已取消' }
]

const statusClass = {
  PENDING: 'orange',
  PAID: 'blue',
  MAKING: 'blue',
  DONE: 'green',
  CANCELLED: 'red'
}

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

async function search() {
  busy.value = true
  try {
    const res = await api.order.list({
      dateFrom: dateFrom.value,
      dateTo: dateTo.value,
      status: status.value,
      keyword: keyword.value
    })
    rows.value = res.rows
    total.value = res.total
  } catch (err) {
    toast.fromError(err, '查询失败：')
  } finally {
    busy.value = false
  }
}

async function openDetail(row) {
  try {
    detail.value = await api.order.detail(row.id)
    cancelReason.value = ''
  } catch (err) {
    toast.fromError(err)
  }
}

/** 收款入口：跳转到收银模块并带上该订单，保证"钱只在一个地方收" */
function goCashier() {
  if (!detail.value) return
  router.push({ name: 'cashier', query: { orderId: String(detail.value.order.id) } })
}

async function cancelOrder() {
  if (!detail.value) return
  if (!cancelReason.value.trim()) {
    toast.warn('请填写作废原因')
    return
  }
  try {
    await api.order.cancel({
      id: detail.value.order.id,
      operatorId: session.operator?.id,
      reason: cancelReason.value
    })
    toast.success('订单已作废')
    await openDetail(detail.value.order)
    await search()
  } catch (err) {
    toast.fromError(err, '作废失败：')
  }
}

/** 出菜单（未结算时用，不含价格） */
async function printSlip() {
  if (!detail.value) return
  try {
    const res = await api.print.orderSlip({ orderId: detail.value.order.id, slipType: 'ORDER' })
    if (res?.skipped) {
      toast.info(res.message || '本单暂无有效菜品')
      return
    }
    if (res?.content && res?.fallback) {
      await printTextDocument({ content: res.content, title: '出菜单' })
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success('出菜单已打印（不含价格）')
    } else {
      toast.warn(res?.message || '打印未完成')
    }
  } catch (err) {
    toast.fromError(err, '打印失败：')
  }
}

async function reprint() {
  if (!detail.value) return
  try {
    const res = await api.print.reprintReceipt({ orderId: detail.value.order.id })
    if (res?.content) {
      await printTextDocument({ content: res.content, title: '顾客小票' })
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success('小票已重打')
    } else {
      toast.warn(res?.message || '打印未完成')
    }
  } catch (err) {
    toast.fromError(err, '打印失败：')
  }
}

const summary = computed(() => {
  const paid = rows.value.filter((r) => ['PAID', 'MAKING', 'DONE'].includes(r.status))
  return {
    count: rows.value.length,
    amount: paid.reduce((s, r) => s + r.paid_cent, 0),
    pending: rows.value.filter((r) => r.status === 'PENDING').length
  }
})

onMounted(search)
</script>

<template>
  <div class="page">
    <!-- 查询条件：字段与按钮统一按 .field 排列，按钮与输入框底对齐 -->
    <div class="panel filters">
      <div class="field">
        <label>开始日期</label>
        <input v-model="dateFrom" type="date" />
      </div>
      <div class="field">
        <label>结束日期</label>
        <input v-model="dateTo" type="date" />
      </div>
      <div class="field">
        <label>状态</label>
        <select v-model="status">
          <option v-for="s in statusOptions" :key="s.value" :value="s.value">{{ s.label }}</option>
        </select>
      </div>
      <div class="field">
        <label>关键字</label>
        <input v-model="keyword" placeholder="订单号 / 桌号" @keyup.enter="search" />
      </div>
      <button class="btn primary" :disabled="busy" @click="search">
        {{ busy ? '查询中…' : '查询' }}
      </button>
    </div>

    <div class="stats">
      <div class="panel stat"><b>{{ total }}</b><span class="muted small">符合条件的订单</span></div>
      <div class="panel stat"><b class="green">¥{{ yuan(summary.amount) }}</b><span class="muted small">本页已收</span></div>
      <div class="panel stat"><b class="orange">{{ summary.pending }}</b><span class="muted small">本页待支付</span></div>
    </div>

    <div class="panel flush">
      <table class="grid">
        <thead>
          <tr>
            <th style="width: 150px">订单号</th>
            <th style="width: 70px">桌号</th>
            <th class="num" style="width: 90px">金额</th>
            <th style="width: 90px">状态</th>
            <th style="width: 110px">支付方式</th>
            <th style="width: 90px">操作员</th>
            <th>下单时间</th>
            <th style="width: 90px"></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="r in rows" :key="r.id">
            <td class="mono">{{ r.order_no }}</td>
            <td>{{ r.table_no || '—' }}</td>
            <td class="mono num">¥{{ yuan(r.total_cent) }}</td>
            <td><span class="tag" :class="statusClass[r.status]">{{ r.status }}</span></td>
            <td class="small">{{ r.pay_method || '—' }}</td>
            <td class="small">{{ r.operator_name || '—' }}</td>
            <td class="small muted">{{ r.created_at }}</td>
            <td><button class="btn sm" @click="openDetail(r)">明细</button></td>
          </tr>
          <tr v-if="!rows.length">
            <td colspan="8" class="muted empty">该条件下没有订单</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div v-if="detail" class="drawer">
      <div class="panel drawer-body">
        <div class="row">
          <h3>订单 {{ detail.order.order_no }}</h3>
          <span class="tag" :class="statusClass[detail.order.status]">{{ detail.order.status }}</span>
          <div class="grow"></div>
          <button class="btn sm" @click="detail = null">关闭</button>
        </div>

        <div class="kv-grid">
          <div class="kv"><span class="muted">桌号</span><b>{{ detail.order.table_no || '—' }}</b></div>
          <div class="kv"><span class="muted">应收</span><b>¥{{ yuan(detail.order.total_cent) }}</b></div>
          <div class="kv"><span class="muted">实收</span><b>¥{{ yuan(detail.order.paid_cent) }}</b></div>
          <div class="kv"><span class="muted">支付方式</span><b>{{ detail.order.pay_method || '—' }}</b></div>
          <div class="kv"><span class="muted">操作员</span><b>{{ detail.order.operator_name || '—' }}</b></div>
          <div class="kv"><span class="muted">确认人</span><b>{{ detail.order.confirmed_by_name || '—' }}</b></div>
          <div class="kv"><span class="muted">下单</span><b class="small">{{ detail.order.created_at }}</b></div>
          <div class="kv"><span class="muted">收款</span><b class="small">{{ detail.order.paid_at || '—' }}</b></div>
        </div>

        <h4>菜品</h4>
        <table class="grid">
          <thead>
            <tr>
              <th>菜品</th>
              <th style="width: 60px">数量</th>
              <th style="width: 80px">单价</th>
              <th style="width: 80px">小计</th>
              <th style="width: 70px">已打</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="it in detail.items" :key="it.id">
              <td>
                {{ it.dish_name }}
                <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
                <span v-if="!it.print_kitchen" class="tag">不打印</span>
              </td>
              <td>{{ it.qty }}</td>
              <td class="mono">{{ yuan(it.price_cent) }}</td>
              <td class="mono">{{ yuan(it.amount_cent) }}</td>
              <td class="muted small">{{ it.printed_qty }}</td>
            </tr>
          </tbody>
        </table>

        <h4>支付流水</h4>
        <table class="grid">
          <thead>
            <tr>
              <th>方式</th>
              <th>状态</th>
              <th>金额</th>
              <th>微信单号</th>
              <th>时间</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in detail.payments" :key="p.id">
              <td>{{ p.method }}</td>
              <td>{{ p.status }}</td>
              <td class="mono">{{ yuan(p.amount_cent) }}</td>
              <td class="mono small">{{ p.transaction_id || p.out_trade_no }}</td>
              <td class="muted small">{{ p.created_at }}</td>
            </tr>
            <tr v-if="!detail.payments.length">
              <td colspan="5" class="muted" style="text-align: center">尚无支付流水</td>
            </tr>
          </tbody>
        </table>

        <div class="actions">
          <button
            v-if="detail.order.status === 'PENDING'"
            class="btn primary"
            @click="goCashier"
          >
            去收银台收款 →
          </button>
          <!-- 顾客小票只在结算后能打；未结算显示"出菜单"（不含价格） -->
          <button v-if="detail.order.status === 'PAID'" class="btn" @click="reprint">重打小票</button>
          <button v-else class="btn" @click="printSlip">打出菜单</button>
          <div class="grow"></div>
          <template v-if="detail.order.status === 'PENDING'">
            <input v-model="cancelReason" class="reason" placeholder="作废原因（必填）" />
            <button class="btn danger" @click="cancelOrder">作废订单</button>
          </template>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
/* 页面骨架、.panel、.field、table.grid、.tag 来自全局令牌 */
.filters {
  display: flex;
  gap: var(--sp-3);
  align-items: flex-end;
  flex-wrap: wrap;
}
.filters .field {
  flex: 1;
  min-width: 140px;
}
.stats {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  gap: var(--sp-3);
}
.stat {
  padding: var(--sp-3) var(--sp-4);
  display: flex;
  flex-direction: column;
  gap: var(--sp-1);
}
.stat b {
  font-size: var(--fs-lg);
}
.green {
  color: var(--c-success);
}
.orange {
  color: var(--c-warn);
}
.empty {
  text-align: center;
  padding: var(--sp-6) 0;
}
/* 明细抽屉 */
.drawer {
  position: fixed;
  inset: 0;
  background: rgba(16, 24, 40, 0.35);
  display: grid;
  place-items: center;
  z-index: 50;
}
.drawer-body {
  width: min(860px, 92vw);
  max-height: 88vh;
  overflow: auto;
  padding: var(--sp-5);
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
}
.kv-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(160px, 1fr));
  gap: var(--sp-2);
}
.kv {
  display: flex;
  flex-direction: column;
  gap: var(--sp-1);
  background: var(--c-subtle);
  padding: var(--sp-2) var(--sp-3);
  border-radius: var(--radius);
}
.actions {
  display: flex;
  gap: var(--sp-3);
  align-items: center;
  border-top: 1px solid var(--c-border);
  padding-top: var(--sp-3);
}
.reason {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-3);
  width: 220px;
}
</style>

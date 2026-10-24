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

/** 分页：订单量大时不能一次全查回来（几千单会把界面和内存一起拖垮） */
const page = ref(1)
const pageSize = ref(20)
const PAGE_SIZES = [20, 50, 100]

/** 整个筛选范围的汇总（不是当前页），对账看这个 */
const summary = ref({ order_count: 0, paid_cent: 0, total_cent: 0, pending_count: 0, cancelled_count: 0 })

const pageCount = computed(() => Math.max(1, Math.ceil(total.value / pageSize.value)))
const rangeText = computed(() => {
  if (!total.value) return '共 0 单'
  const from = (page.value - 1) * pageSize.value + 1
  const to = Math.min(page.value * pageSize.value, total.value)
  return `第 ${from}-${to} 单 / 共 ${total.value} 单`
})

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

/** 查询：条件变化时回到第 1 页 */
async function search({ resetPage = true } = {}) {
  if (resetPage) page.value = 1
  busy.value = true
  try {
    const res = await api.order.list({
      dateFrom: dateFrom.value,
      dateTo: dateTo.value,
      status: status.value,
      keyword: keyword.value,
      limit: pageSize.value,
      offset: (page.value - 1) * pageSize.value
    })
    rows.value = res.rows
    total.value = res.total
    if (res.summary) summary.value = res.summary
  } catch (err) {
    toast.fromError(err, '查询失败：')
  } finally {
    busy.value = false
  }
}

/** 翻页 */
function gotoPage(next) {
  const target = Math.min(Math.max(1, next), pageCount.value)
  if (target === page.value) return
  page.value = target
  search({ resetPage: false })
}

/** 改每页条数：回到第 1 页重新查 */
function changePageSize() {
  search({ resetPage: true })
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
        <input v-model="keyword" placeholder="订单号 / 桌号" @keyup.enter="search()" />
      </div>
      <button class="btn primary" :disabled="busy" @click="search()">
        {{ busy ? '查询中…' : '查询' }}
      </button>
    </div>

    <!-- 汇总口径是**整个筛选范围**，不是当前页 -->
    <div class="stats">
      <div class="panel stat"><b>{{ summary.order_count }}</b><span class="muted small">订单数</span></div>
      <div class="panel stat">
        <b class="green">¥{{ yuan(summary.paid_cent) }}</b><span class="muted small">已收合计</span>
      </div>
      <div class="panel stat">
        <b>¥{{ yuan(summary.total_cent) }}</b><span class="muted small">订单金额合计</span>
      </div>
      <div class="panel stat"><b class="orange">{{ summary.pending_count }}</b><span class="muted small">待支付</span></div>
      <div class="panel stat"><b class="red">{{ summary.cancelled_count }}</b><span class="muted small">已作废</span></div>
    </div>

    <div class="panel flush list-panel">
      <div class="list-scroll">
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

      <!-- 分页：订单量大时只取当前页，翻页不重新渲染全部 -->
      <div class="pager">
        <span class="muted small">{{ rangeText }}</span>
        <div class="grow"></div>
        <span class="muted small">每页</span>
        <select v-model.number="pageSize" class="pager-size" @change="changePageSize">
          <option v-for="n in PAGE_SIZES" :key="n" :value="n">{{ n }}</option>
        </select>
        <button class="btn sm" :disabled="busy || page <= 1" @click="gotoPage(1)">« 首页</button>
        <button class="btn sm" :disabled="busy || page <= 1" @click="gotoPage(page - 1)">‹ 上一页</button>
        <span class="small mono">{{ page }} / {{ pageCount }}</span>
        <button class="btn sm" :disabled="busy || page >= pageCount" @click="gotoPage(page + 1)">下一页 ›</button>
        <button class="btn sm" :disabled="busy || page >= pageCount" @click="gotoPage(pageCount)">末页 »</button>
      </div>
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
  grid-template-columns: repeat(auto-fit, minmax(130px, 1fr));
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
.red {
  color: var(--c-danger);
}
/* 列表区：占满剩余高度，表格在内部滚动 ——
   订单变多时页面不会整体被顶长、也不会被裁掉看不全。 */
.list-panel {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}
.list-scroll {
  flex: 1;
  min-height: 0;
  overflow: auto;
}
/* 分页条：固定在列表底部 */
.pager {
  display: flex;
  align-items: center;
  gap: var(--sp-2);
  padding: var(--sp-2) var(--sp-3);
  border-top: 1px solid var(--c-border);
  background: var(--c-subtle);
  flex-wrap: wrap;
}
.pager-size {
  border: 1px solid var(--c-border);
  border-radius: var(--radius-sm);
  padding: 3px 6px;
  background: var(--c-panel);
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

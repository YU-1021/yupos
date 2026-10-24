<script setup>
/**
 * 点单模块（完整点单工作台）
 *
 * 职责：选菜、开单、挂单/取单、加菜、删菜、改桌号 —— 只负责"把单开对"。
 * 收款一律由「收银」模块完成，本页不出现任何支付入口，避免两个模块职责重叠。
 *
 * 桌号：大排档场景用纯数字（1、2、3…），可留空表示打包带走。
 */
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { printKitchenTicket } from '../utils/printWindow.js'

const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

/** 'draft' = 正在组建新单；'edit' = 正在改一张已挂的待支付单 */
const mode = ref('draft')
const activeOrder = ref(null)
const pendingAdds = ref([])

const categories = ref([])
const dishes = ref([])
const activeCategory = ref(null)
const keyword = ref('')
const openOrders = ref([])
const busy = ref(false)

const scanBuffer = ref('')
const scanInput = ref(null)
const tableNo = ref('')
const peopleCount = ref(0)
const remark = ref('')

const TABLE_PRESETS = Array.from({ length: 12 }, (_, i) => String(i + 1))

const visibleDishes = computed(() => {
  const kw = keyword.value.trim()
  let list = dishes.value
  if (activeCategory.value) list = list.filter((d) => d.category_id === activeCategory.value)
  if (!kw) return list
  return list.filter((d) => d.name.includes(kw) || (d.code || '').includes(kw))
})

/** 当前编辑区的明细行（改单模式下把待加菜品单独标出来） */
const orderItems = computed(() => activeOrder.value?.items || [])
const draftTotal = computed(() => pendingAdds.value.reduce((s, i) => s + i.price_cent * i.qty, 0))
const activeTotal = computed(() => Number(activeOrder.value?.order?.total_cent || 0))
const editingTotal = computed(() => activeTotal.value + draftTotal.value)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

function tableLabel(order) {
  return order?.table_no ? `${order.table_no} 号桌` : '打包'
}

// ─────────────────────────── 菜单与挂单加载 ───────────────────────────

async function loadMenu() {
  const [catRes, dishRes] = await Promise.all([api.menu.categories(), api.menu.dishes({})])
  categories.value = catRes.rows
  dishes.value = dishRes.rows
  if (!activeCategory.value && categories.value.length) activeCategory.value = categories.value[0].id
}

async function loadOpenOrders() {
  const res = await api.order.openList({})
  openOrders.value = res.rows
  // 正在改的单若已被别处结账/作废，就退回新建模式，避免对着失效单继续改
  if (activeOrder.value) {
    const still = res.rows.find((r) => r.id === activeOrder.value.order.id)
    if (!still) {
      resetDraft()
      toast.warn('该订单已不在待支付列表（可能已结账或作废），已退出改单')
    }
  }
}

// ─────────────────────────── 购物车操作 ───────────────────────────

function addDish(dish) {
  const row = pendingAdds.value.find((i) => i.dishId === dish.id)
  if (row) row.qty += 1
  else
    pendingAdds.value.push({
      dishId: dish.id,
      name: dish.name,
      price_cent: dish.price_cent,
      qty: 1,
      remark: '',
      print_kitchen: dish.print_kitchen
    })
}

function changeQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) pendingAdds.value = pendingAdds.value.filter((i) => i !== row)
}

function resetDraft() {
  mode.value = 'draft'
  activeOrder.value = null
  pendingAdds.value = []
  tableNo.value = ''
  peopleCount.value = 0
  remark.value = ''
}

/** 扫码枪：回车提交 */
async function onScanEnter() {
  const code = scanBuffer.value.trim()
  scanBuffer.value = ''
  if (!code) return
  const exact = dishes.value.find((d) => d.code === code || d.name === code)
  if (exact) {
    addDish(exact)
    toast.success(`已加入：${exact.name}`)
    return
  }
  try {
    const res = await api.menu.lookupByCode(code)
    if (res?.row) {
      addDish(res.row)
      toast.success(`已加入：${res.row.name}`)
    } else {
      toast.warn(`未找到菜品：${code}`)
    }
  } catch (err) {
    toast.fromError(err)
  }
}

// ─────────────────────────── 开单 / 加菜 / 改单 ───────────────────────────

async function createOrder() {
  if (!pendingAdds.value.length) {
    toast.warn('请先选择菜品')
    return
  }
  busy.value = true
  try {
    const res = await api.order.create({
      tableNo: tableNo.value || null,
      peopleCount: Number(peopleCount.value) || 0,
      remark: remark.value || null,
      items: pendingAdds.value.map((i) => ({ dishId: i.dishId, qty: i.qty, remark: i.remark }))
    })
    toast.success(`已开单 ${res.order.order_no}，${tableLabel(res.order)}，应收 ¥${yuan(res.order.total_cent)}`)
    pendingAdds.value = []
    await loadOpenOrders()
    // 开单后立刻进入改单模式，方便继续加菜或改桌号
    await openOrder(res.order.id)
    autoPrintKitchen(res.order.id)
  } catch (err) {
    toast.fromError(err, '开单失败：')
  } finally {
    busy.value = false
  }
}

async function saveAdditions() {
  if (!pendingAdds.value.length) {
    toast.warn('没有新增菜品')
    return
  }
  busy.value = true
  try {
    const res = await api.order.addItems({
      orderId: activeOrder.value.order.id,
      items: pendingAdds.value.map((i) => ({ dishId: i.dishId, qty: i.qty, remark: i.remark }))
    })
    toast.success(`已加菜，现合计 ¥${yuan(res.order.total_cent)}`)
    pendingAdds.value = []
    await loadOpenOrders()
    await openOrder(res.order.id)
    autoPrintKitchen(res.order.id, true)
  } catch (err) {
    toast.fromError(err, '加菜失败：')
  } finally {
    busy.value = false
  }
}

async function openOrder(id) {
  try {
    const detail = await api.order.detail(id)
    activeOrder.value = detail
    mode.value = 'edit'
    tableNo.value = detail.order.table_no || ''
    peopleCount.value = detail.order.people_count || 0
    remark.value = detail.order.remark || ''
  } catch (err) {
    toast.fromError(err, '读取订单失败：')
  }
}

/** 取单 = 把挂着的单读进编辑区继续加菜/改桌号 */
async function pickUpOrder(row) {
  pendingAdds.value = []
  await openOrder(row.id)
  toast.info(`已取单：${row.order_no}（${tableLabel(row)}）`)
}

async function removeItem(item) {
  if (!confirm(`从本单移除「${item.dish_name}」？`)) return
  try {
    const res = await api.order.removeItem({ orderId: activeOrder.value.order.id, itemId: item.id })
    activeOrder.value = res
    await loadOpenOrders()
  } catch (err) {
    toast.fromError(err, '移除失败：')
  }
}

async function saveOrderMeta() {
  if (mode.value !== 'edit') return
  try {
    const res = await api.order.update({
      id: activeOrder.value.order.id,
      tableNo: tableNo.value || null,
      peopleCount: Number(peopleCount.value) || 0,
      remark: remark.value || null
    })
    activeOrder.value = res
    await loadOpenOrders()
    toast.success('已保存')
  } catch (err) {
    toast.fromError(err, '保存失败：')
  }
}

async function cancelOrder() {
  if (mode.value !== 'edit') return
  const reason = prompt('作废原因（必填）')
  if (!reason || !reason.trim()) return
  try {
    await api.order.cancel({
      id: activeOrder.value.order.id,
      operatorId: session.operator?.id,
      reason: reason.trim()
    })
    toast.success('已作废')
    resetDraft()
    await loadOpenOrders()
  } catch (err) {
    toast.fromError(err, '作废失败：')
  }
}

/** 厨房单打印：P4 阶段才实现，此处明确提示而不是静默无反应 */
async function autoPrintKitchen(orderId, incremental = false) {
  try {
    const res = await api.print.kitchen({ orderId })
    const r = await printKitchenTicket(res)
    toast.success(r?.message || '厨房单已发送')
  } catch (err) {
    if (err.code === 'NOT_IMPLEMENTED') {
      toast.warn('厨房单打印将在下一阶段接入，本单已记录，先手工通知厨房')
    } else {
      toast.fromError(err, '厨房单打印失败：')
    }
  }
}

function goCashier() {
  if (mode.value === 'edit' && activeOrder.value) {
    router.push({ name: 'cashier', query: { orderId: String(activeOrder.value.order.id) } })
  } else {
    router.push({ name: 'cashier' })
  }
}

function onKeydown(e) {
  if (e.key === 'F2') {
    e.preventDefault()
    scanInput.value?.focus()
  }
  if (e.key === 'Escape' && mode.value === 'edit') resetDraft()
}

let offOrderChanged = null

onMounted(async () => {
  await loadMenu()
  await loadOpenOrders()
  nextTick(() => scanInput.value?.focus())
  window.addEventListener('keydown', onKeydown)
  offOrderChanged = api.on('orderChanged', () => {
    loadOpenOrders()
  })
})

onUnmounted(() => {
  window.removeEventListener('keydown', onKeydown)
  offOrderChanged?.()
})
</script>

<template>
  <div class="order-page">
    <!-- 左：菜单 -->
    <div class="left">
      <div class="panel scan-bar">
        <span class="muted">扫码(F2)</span>
        <input
          ref="scanInput"
          v-model="scanBuffer"
          class="grow ime-off"
          placeholder="扫描菜品条码 / 助记码后回车"
          @keyup.enter="onScanEnter"
        />
        <input v-model="keyword" class="search" placeholder="搜索菜名" />
      </div>

      <div class="cats">
        <button class="btn sm" :class="{ primary: activeCategory === null }" @click="activeCategory = null">
          全部
        </button>
        <button
          v-for="c in categories"
          :key="c.id"
          class="btn sm"
          :class="{ primary: activeCategory === c.id }"
          @click="activeCategory = c.id"
        >
          {{ c.name }}
        </button>
      </div>

      <div class="dish-grid">
        <button v-for="d in visibleDishes" :key="d.id" class="dish" @click="addDish(d)">
          <div class="dish-name">{{ d.name }}</div>
          <div class="dish-price">¥{{ yuan(d.price_cent) }}</div>
          <div class="dish-meta muted">
            <span v-if="d.code" class="mono">{{ d.code }}</span>
            <span v-if="!d.print_kitchen" class="tag">不打印</span>
          </div>
        </button>
        <div v-if="!visibleDishes.length" class="muted empty">该分类下暂无菜品</div>
      </div>
    </div>

    <!-- 中：当前单 -->
    <div class="panel mid">
      <div class="row head">
        <span class="tag" :class="mode === 'edit' ? 'blue' : 'orange'">
          {{ mode === 'edit' ? '改单中' : '新单' }}
        </span>
        <strong v-if="mode === 'edit'" class="mono">{{ activeOrder.order.order_no }}</strong>
        <span v-else class="muted">尚未开单</span>
        <div class="grow"></div>
        <button v-if="mode === 'edit'" class="btn sm" @click="resetDraft">退出改单 (Esc)</button>
      </div>

      <div class="table-picker">
        <div class="row">
          <span class="muted">桌号</span>
          <button
            v-for="t in TABLE_PRESETS"
            :key="t"
            class="tbtn"
            :class="{ on: tableNo === t }"
            @click="tableNo = tableNo === t ? '' : t"
          >
            {{ t }}
          </button>
          <input
            v-model="tableNo"
            class="tinput ime-off"
            placeholder="或输入"
            @keyup.enter="saveOrderMeta"
          />
          <button class="btn sm" :class="{ primary: tableNo === '' }" @click="tableNo = ''">打包带走</button>
        </div>
        <div class="row">
          <span class="muted">人数</span>
          <input v-model.number="peopleCount" type="number" min="0" class="tinput ime-off" />
          <span class="muted">整单备注</span>
          <input v-model="remark" class="grow" placeholder="如：一起上 / 分两桌" />
          <button v-if="mode === 'edit'" class="btn sm" @click="saveOrderMeta">保存桌号备注</button>
        </div>
      </div>

      <div class="cart">
        <table class="grid">
          <thead>
            <tr>
              <th>菜品</th>
              <th style="width: 92px">数量</th>
              <th style="width: 80px">小计</th>
              <th style="width: 40px"></th>
            </tr>
          </thead>
          <tbody>
            <!-- 改单模式：已落库的明细 -->
            <template v-if="mode === 'edit'">
              <tr v-for="it in orderItems" :key="`db-${it.id}`" class="saved">
                <td>
                  {{ it.dish_name }}
                  <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
                  <span v-if="it.printed_qty > 0" class="tag green" title="已出厨房单">已打×{{ it.printed_qty }}</span>
                </td>
                <td>{{ it.qty }}</td>
                <td class="mono">{{ yuan(it.amount_cent) }}</td>
                <td>
                  <button class="btn sm danger" @click="removeItem(it)">×</button>
                </td>
              </tr>
            </template>

            <!-- 新增（未落库）明细 -->
            <tr v-for="row in pendingAdds" :key="`new-${row.dishId}`" :class="{ draft: mode === 'edit' }">
              <td>
                <div>
                  {{ row.name }}
                  <span v-if="mode === 'edit'" class="tag orange">待加</span>
                </div>
                <input v-model="row.remark" class="remark" placeholder="备注：少辣 / 免葱" />
              </td>
              <td>
                <div class="qty">
                  <button class="btn sm" @click="changeQty(row, -1)">－</button>
                  <span>{{ row.qty }}</span>
                  <button class="btn sm" @click="changeQty(row, 1)">＋</button>
                </div>
              </td>
              <td class="mono">{{ yuan(row.price_cent * row.qty) }}</td>
              <td><button class="btn sm danger" @click="changeQty(row, -row.qty)">×</button></td>
            </tr>

            <tr v-if="!orderItems.length && !pendingAdds.length">
              <td colspan="4" class="muted" style="text-align: center; padding: 24px">
                点击左侧菜品或使用扫码枪添加
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <div class="foot">
        <div class="row">
          <span class="muted" v-if="mode === 'edit'">
            已下单 ¥{{ yuan(activeTotal) }}
            <template v-if="draftTotal > 0"> ＋ 待加 ¥{{ yuan(draftTotal) }}</template>
          </span>
          <span class="muted" v-else>共 {{ pendingAdds.length }} 项</span>
          <div class="grow"></div>
          <span class="muted">合计</span>
          <strong class="total">¥{{ yuan(editingTotal) }}</strong>
        </div>

        <div class="row">
          <template v-if="mode === 'edit'">
            <button class="btn" :disabled="busy || !pendingAdds.length" @click="saveAdditions">
              保存加菜（{{ pendingAdds.length }}）
            </button>
            <button class="btn" @click="autoPrintKitchen(activeOrder.order.id, true)">补打厨房单</button>
            <button class="btn danger" @click="cancelOrder">作废整单</button>
            <div class="grow"></div>
            <button class="btn primary" @click="goCashier">去收银 →</button>
          </template>
          <template v-else>
            <button class="btn primary block" :disabled="busy || !pendingAdds.length" @click="createOrder">
              {{ busy ? '开单中…' : '确认开单（挂单）' }}
            </button>
          </template>
        </div>
      </div>
    </div>

    <!-- 右：挂单列表 -->
    <div class="panel right">
      <div class="row">
        <h3>未结账（{{ openOrders.length }}）</h3>
        <div class="grow"></div>
        <button class="btn sm" @click="loadOpenOrders">刷新</button>
      </div>
      <div class="open-list">
        <button
          v-for="o in openOrders"
          :key="o.id"
          class="open-item"
          :class="{ active: mode === 'edit' && activeOrder?.order?.id === o.id }"
          @click="pickUpOrder(o)"
        >
          <div class="row">
            <strong class="table-no">{{ o.table_no || '打包' }}</strong>
            <span class="mono small">{{ o.order_no }}</span>
            <div class="grow"></div>
            <strong class="mono">¥{{ yuan(o.total_cent) }}</strong>
          </div>
          <div class="muted small ellipsis">{{ o.items_summary || '—' }}</div>
          <div class="muted tiny">
            {{ o.qty_total }} 件 · {{ o.operator_name || '—' }} · {{ (o.created_at || '').slice(11, 16) }}
          </div>
        </button>
        <div v-if="!openOrders.length" class="muted small" style="padding: 16px; text-align: center">
          暂无未结账订单
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.order-page {
  display: grid;
  grid-template-columns: 1fr 460px 280px;
  gap: 12px;
  height: 100%;
}
.left {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-width: 0;
}
.scan-bar {
  padding: 10px;
  display: flex;
  gap: 10px;
  align-items: center;
}
.scan-bar input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 8px 10px;
  outline: none;
}
.scan-bar input:focus {
  border-color: var(--c-primary);
}
.search {
  width: 150px;
}
.cats {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}
.dish-grid {
  flex: 1;
  min-height: 0;
  overflow: auto;
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(136px, 1fr));
  gap: 10px;
  align-content: start;
}
.dish {
  background: #fff;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 12px;
  text-align: left;
  display: flex;
  flex-direction: column;
  gap: 6px;
  min-height: 84px;
}
.dish:hover {
  border-color: var(--c-primary);
  box-shadow: var(--shadow);
}
.dish-name {
  font-weight: 600;
}
.dish-price {
  color: var(--c-danger);
  font-weight: 600;
}
.dish-meta {
  display: flex;
  gap: 6px;
  align-items: center;
  font-size: 12px;
}
.empty {
  grid-column: 1 / -1;
  text-align: center;
  padding: 40px;
}
.mid {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  min-height: 0;
}
.head {
  padding-bottom: 8px;
  border-bottom: 1px solid var(--c-border);
}
.table-picker {
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.table-picker .row {
  flex-wrap: wrap;
  gap: 6px;
}
.tbtn {
  width: 34px;
  height: 32px;
  border: 1px solid var(--c-border);
  background: #fff;
  border-radius: var(--radius);
  font-weight: 600;
}
.tbtn.on {
  background: var(--c-primary);
  border-color: var(--c-primary);
  color: #fff;
}
.tinput {
  width: 76px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 6px 8px;
}
.cart {
  flex: 1;
  overflow: auto;
  min-height: 0;
}
.cart tr.saved td {
  background: #fbfdff;
}
.cart tr.draft td {
  background: #fffdf7;
}
.remark {
  border: 1px dashed var(--c-border);
  border-radius: 4px;
  padding: 3px 6px;
  font-size: 12px;
  width: 100%;
  margin-top: 4px;
}
.qty {
  display: flex;
  gap: 6px;
  align-items: center;
}
.foot {
  border-top: 1px solid var(--c-border);
  padding-top: 10px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}
.total {
  font-size: 24px;
  color: var(--c-danger);
}
.block {
  width: 100%;
  padding: 12px;
  font-size: 16px;
}
.right {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 12px;
  min-height: 0;
}
h3 {
  margin: 0;
  font-size: 15px;
}
.open-list {
  flex: 1;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.open-item {
  text-align: left;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: #fff;
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.open-item:hover {
  border-color: var(--c-primary);
}
.open-item.active {
  border-color: var(--c-primary);
  background: var(--c-primary-dim);
}
.table-no {
  font-size: 16px;
  color: var(--c-primary);
}
.ellipsis {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.small {
  font-size: 12px;
}
.tiny {
  font-size: 11px;
}
</style>

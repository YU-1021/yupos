<script setup>
/**
 * 点单页（选菜 + 开单 / 加菜）。
 *
 * 与旧版的区别：
 *   · **不再有 draft/edit 两套界面**。路由带 orderId 时就是"给这张单加菜"，
 *     不带就是"开新单"，两者共用同一个购物车组件，只有确认动作不同。
 *   · 明细展示只有一处（CartPanel），不再自己拼三个区块。
 *   · 出单/退菜/补打都在订单详情页（/order/:id）完成；本页只负责"把菜选对、把单开对"。
 *
 * 之所以这么切：大排档的实际动线是"先点单 → 再去收银台"，开单和改单是两件事，
 * 混在一个界面里就会出现"这按钮现在到底是加菜还是下单"的困惑。
 */
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import MenuBrowser from '../components/order/MenuBrowser.vue'
import CartPanel from '../components/order/CartPanel.vue'
import OpenOrderList from '../components/order/OpenOrderList.vue'

const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

const menuRef = ref(null)
const scanFallback = ref(null)

/** 加菜模式：路由带 orderId 时进入 */
const targetOrderId = computed(() => Number(route.params.id) || null)
const isAdding = computed(() => !!targetOrderId.value)

const targetOrder = ref(null)
const rows = ref([])
const openOrders = ref([])
const busy = ref(false)

const tableNo = ref('')
const peopleCount = ref(0)
const remark = ref('')
const custom = ref({ name: '', amount: '', qty: 1 })
const TABLE_PRESETS = Array.from({ length: 12 }, (_, i) => String(i + 1))

const totalCent = computed(() => rows.value.reduce((s, r) => s + r.price_cent * r.qty, 0))
const orderTotalBefore = computed(() => Number(targetOrder.value?.summary?.total_cent || 0))
const payableTotal = computed(() =>
  isAdding.value ? orderTotalBefore.value + totalCent.value : totalCent.value
)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

let rowKey = 0
function addDish(dish) {
  const hit = rows.value.find((r) => !r.isCustom && r.dishId === dish.id)
  if (hit) hit.qty += 1
  else
    rows.value.push({
      key: ++rowKey,
      dishId: dish.id,
      name: dish.name,
      price_cent: dish.price_cent,
      qty: 1,
      remark: '',
      isCustom: false
    })
}

/** 临时菜品：排在最前，不进厨房单 */
function addCustomDish() {
  const name = custom.value.name.trim()
  if (!name) {
    toast.warn('请填写临时菜品名称')
    return
  }
  const priceCent = Math.round(Number(custom.value.amount) * 100)
  if (!Number.isFinite(priceCent) || priceCent <= 0) {
    toast.warn('请填写临时菜品金额')
    return
  }
  const qty = Number(custom.value.qty) || 1
  rows.value.unshift({
    key: ++rowKey,
    dishId: null,
    name,
    price_cent: priceCent,
    qty: qty > 0 ? qty : 1,
    remark: '',
    isCustom: true
  })
  custom.value = { name: '', amount: '', qty: 1 }
  toast.success(`已加入临时菜品：${name}`)
}

function changeQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) rows.value = rows.value.filter((r) => r !== row)
}

function clearCart() {
  if (!rows.value.length) return
  if (confirm('清空当前已选菜品？')) rows.value = []
}

// ─────────────────────────── 数据 ───────────────────────────

async function loadOpenOrders() {
  const res = await api.order.openList({})
  openOrders.value = res.rows
}

async function loadTarget(id) {
  try {
    targetOrder.value = await api.order.detail(id)
  } catch (err) {
    toast.fromError(err, '该订单不可加菜：')
    router.replace({ name: 'order' })
  }
}

function buildItems() {
  return rows.value.map((r) =>
    r.isCustom
      ? { isCustom: true, name: r.name, priceCent: r.price_cent, qty: r.qty }
      : { dishId: r.dishId, qty: r.qty, remark: r.remark || null }
  )
}

/** 开新单 */
async function createOrder() {
  if (!rows.value.length) {
    toast.warn('请先选择菜品')
    return
  }
  busy.value = true
  try {
    const res = await api.order.create({
      tableNo: tableNo.value || null,
      peopleCount: Number(peopleCount.value) || 0,
      remark: remark.value || null,
      items: buildItems()
    })
    toast.success(`已开单 ${res.order.order_no}，${res.order.table_no ? res.order.table_no + ' 号桌' : '打包'}，应收 ¥${yuan(res.summary.total_cent)}`)
    rows.value = []
    tableNo.value = ''
    peopleCount.value = 0
    remark.value = ''
    await loadOpenOrders()
    // 开单后直接进入订单详情：那里才能出单到厨房、加菜、去收银
    router.push({ name: 'order-detail', params: { id: res.order.id }, query: { fresh: '1' } })
  } catch (err) {
    toast.fromError(err, '开单失败：')
  } finally {
    busy.value = false
  }
}

/** 给已有订单加菜 */
async function saveAdditions() {
  if (!rows.value.length) {
    toast.warn('请先选择菜品')
    return
  }
  busy.value = true
  try {
    const res = await api.order.addItems({ orderId: targetOrderId.value, items: buildItems() })
    toast.success(`已加菜，现合计 ¥${yuan(res.summary.total_cent)}`)
    rows.value = []
    await loadOpenOrders()
    router.push({ name: 'order-detail', params: { id: targetOrderId.value } })
  } catch (err) {
    toast.fromError(err, '加菜失败：')
  } finally {
    busy.value = false
  }
}

function pickOpenOrder(row) {
  router.push({ name: 'order-detail', params: { id: row.id } })
}

// ─────────────────────────── 交互 ───────────────────────────

function onKeydown(e) {
  if (e.key === 'F2') {
    e.preventDefault()
    menuRef.value?.focusScan()
  }
  if (e.key === 'F3') {
    e.preventDefault()
    scanFallback.value?.focus()
  }
}

onMounted(async () => {
  await loadOpenOrders()
  if (targetOrderId.value) await loadTarget(targetOrderId.value)
  nextTick(() => menuRef.value?.focusScan())
  window.addEventListener('keydown', onKeydown)
})

onUnmounted(() => window.removeEventListener('keydown', onKeydown))
</script>

<template>
  <div class="order-page">
    <!-- 左：菜单 -->
    <div class="panel left">
      <div class="row page-head">
        <strong>{{ isAdding ? '给这张单加菜' : '点单' }}</strong>
        <span v-if="isAdding && targetOrder" class="tag blue">
          {{ targetOrder.order.table_no || '打包' }} · {{ targetOrder.order.order_no }}
        </span>
        <span class="muted small">F2 扫码 · F3 临时菜品</span>
        <div class="grow"></div>
        <router-link v-if="isAdding" class="btn sm" :to="{ name: 'order-detail', params: { id: targetOrderId } }">
          返回订单详情
        </router-link>
      </div>

      <MenuBrowser ref="menuRef" @pick="addDish" />
    </div>

    <!-- 右：当前选择 + 挂单 -->
    <div class="panel right">
      <CartPanel
        mode="draft"
        :draft-rows="rows"
        @change-qty="changeQty"
        @remove-draft="changeQty($event, -$event.qty)"
      >
        <template #head>
          <div class="cart-head">
            <!-- 新建单：桌号快选 -->
            <div v-if="!isAdding" class="row wrap">
              <span class="muted small">桌号</span>
              <button
                v-for="t in TABLE_PRESETS"
                :key="t"
                class="tbtn"
                :class="{ on: tableNo === t }"
                @click="tableNo = tableNo === t ? '' : t"
              >{{ t }}</button>
              <input v-model="tableNo" class="tinput ime-off" placeholder="或输入" />
              <button class="btn sm" :class="{ primary: tableNo === '' }" @click="tableNo = ''">打包</button>
            </div>

            <!-- 临时菜品 -->
            <div class="row custom-row">
              <span class="tag orange">临时菜品</span>
              <input ref="scanFallback" v-model="custom.name" class="grow" placeholder="菜名（菜单里没有的菜）" />
              <input v-model="custom.amount" class="tinput ime-off" placeholder="金额" />
              <input v-model.number="custom.qty" type="number" min="1" class="tinput ime-off" />
              <button class="btn sm" @click="addCustomDish">加入</button>
            </div>

            <div v-if="!isAdding" class="row">
              <span class="muted small">人数</span>
              <input v-model.number="peopleCount" type="number" min="0" class="tinput ime-off" />
              <input v-model="remark" class="grow remark-input" placeholder="整单备注" />
            </div>
          </div>
        </template>
      </CartPanel>

      <div class="row cart-actions">
        <button class="btn sm" :disabled="!rows.length" @click="clearCart">清空</button>
        <div class="grow"></div>
        <span class="muted small">
          {{ isAdding ? `本单已有 ¥${yuan(orderTotalBefore)} ＋ 本次 ¥${yuan(totalCent)}` : `应收 ¥${yuan(totalCent)}` }}
        </span>
      </div>

      <button
        v-if="!isAdding"
        class="btn primary block"
        :disabled="busy || !rows.length"
        @click="createOrder"
      >
        {{ busy ? '开单中…' : `确认开单（${rows.length} 项 · ¥${yuan(totalCent)}）` }}
      </button>
      <button v-else class="btn primary block" :disabled="busy || !rows.length" @click="saveAdditions">
        {{ busy ? '保存中…' : `保存加菜（${rows.length} 项 · ¥${yuan(totalCent)}）` }}
      </button>

      <OpenOrderList :orders="openOrders" @pick="pickOpenOrder" @refresh="loadOpenOrders" />
    </div>
  </div>
</template>

<style scoped>
.order-page {
  display: grid;
  grid-template-columns: 1fr 420px;
  gap: var(--sp-3);
  height: 100%;
}
.left,
.right {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  padding: var(--sp-3);
  min-height: 0;
}
.page-head {
  gap: var(--sp-3);
  flex-wrap: wrap;
}
.cart-head {
  display: flex;
  flex-direction: column;
  gap: var(--sp-2);
  padding-bottom: var(--sp-2);
  border-bottom: 1px dashed var(--c-border);
}
.wrap {
  flex-wrap: wrap;
  gap: var(--sp-2);
}
.custom-row {
  gap: var(--sp-2);
}
.tbtn {
  min-width: 32px;
  height: 30px;
  padding: 0 var(--sp-2);
  border: 1px solid var(--c-border);
  background: var(--c-panel);
  border-radius: var(--radius);
  font-weight: 600;
}
.tbtn.on {
  background: var(--c-primary);
  border-color: var(--c-primary);
  color: var(--c-panel);
}
.tinput {
  width: 72px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-2);
}
.remark-input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-2);
}
.cart-actions {
  border-top: 1px solid var(--c-border);
  padding-top: var(--sp-2);
}
.block {
  width: 100%;
  padding: var(--sp-3);
  font-size: 15px;
}
</style>

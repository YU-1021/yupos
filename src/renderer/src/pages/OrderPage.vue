<script setup>
/**
 * 点单模块（完整点单工作台）
 *
 * 职责：选菜、开单、挂单/取单、加菜、退菜、改桌号 —— 只负责"把单开对"。
 * 收款一律由「收银」模块完成，本页不出现任何支付入口。
 *
 * 明细采用**追加式留痕**（对应 migration 002）：
 *   原始行  —— 开单时写入
 *   加菜行  —— 单独成行，可送一张"加菜单"给厨房
 *   退菜行  —— 不删原行，只追加留痕，可送一张"退菜单"给厨房
 * 因此界面上订单下方会明确列出「加菜」与「已退」两个区块。
 *
 * 临时菜品：手工输入名称与金额，排在整个订单第一位，且不进厨房分单。
 */
import { computed, nextTick, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { printTextDocuments } from '../utils/printWindow.js'

const route = useRoute()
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
const printing = ref('')

const scanBuffer = ref('')
const scanInput = ref(null)
const customNameInput = ref(null)
const tableNo = ref('')
const peopleCount = ref(0)
const remark = ref('')

const custom = reactive({ name: '', amount: '', qty: 1 })

const TABLE_PRESETS = Array.from({ length: 12 }, (_, i) => String(i + 1))

const visibleDishes = computed(() => {
  const kw = keyword.value.trim()
  let list = dishes.value
  if (activeCategory.value) list = list.filter((d) => d.category_id === activeCategory.value)
  if (!kw) return list
  return list.filter((d) => d.name.includes(kw) || (d.code || '').includes(kw))
})

const orderItems = computed(() => activeOrder.value?.items || [])
/** 原始行（含临时菜品，临时菜品已在服务端置顶） */
const normalItems = computed(() => activeOrder.value?.groups?.normal || [])
/** 加菜行 */
const addedItems = computed(() => activeOrder.value?.groups?.added || [])
/** 退菜留痕行 */
const voidedItems = computed(() => activeOrder.value?.groups?.voided || [])

const draftTotal = computed(() => pendingAdds.value.reduce((s, i) => s + i.price_cent * i.qty, 0))
const activeTotal = computed(() => Number(activeOrder.value?.summary?.total_cent ?? activeOrder.value?.order?.total_cent ?? 0))
const editingTotal = computed(() => activeTotal.value + draftTotal.value)

/** 还没出过厨房单的变更数量（加菜 + 退菜），用于顶部提醒 */
const pendingChangeCount = computed(
  () =>
    addedItems.value.filter((r) => !r.printed_ticket_id).length +
    voidedItems.value.filter((r) => !r.printed_ticket_id).length
)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

function tableLabel(order) {
  return order?.table_no ? `${order.table_no} 号桌` : '打包'
}

// ─────────────────────────── 加载 ───────────────────────────

async function loadMenu() {
  const [catRes, dishRes] = await Promise.all([api.menu.categories(), api.menu.dishes({})])
  categories.value = catRes.rows
  dishes.value = dishRes.rows
  if (!activeCategory.value && categories.value.length) activeCategory.value = categories.value[0].id
}

async function loadOpenOrders() {
  const res = await api.order.openList({})
  openOrders.value = res.rows
  if (activeOrder.value && !res.rows.some((r) => r.id === activeOrder.value.order.id)) {
    resetDraft()
    toast.warn('该订单已不在待处理列表（可能已结账或作废），已退出改单')
  }
}

// ─────────────────────────── 购物车 ───────────────────────────

function addDish(dish) {
  const row = pendingAdds.value.find((i) => i.isCustom === false && i.dishId === dish.id)
  if (row) row.qty += 1
  else
    pendingAdds.value.push({
      dishId: dish.id,
      name: dish.name,
      price_cent: dish.price_cent,
      qty: 1,
      remark: '',
      print_kitchen: dish.print_kitchen,
      isCustom: false
    })
}

/** 临时菜品：排在待加列表第一位（视觉上也置顶） */
function addCustomDish() {
  const name = custom.name.trim()
  if (!name) {
    toast.warn('请填写临时菜品名称')
    customNameInput.value?.focus()
    return
  }
  const priceCent = Math.round(Number(custom.amount) * 100)
  if (!Number.isFinite(priceCent) || priceCent <= 0) {
    toast.warn('请填写临时菜品金额')
    return
  }
  const qty = Number(custom.qty) || 1
  pendingAdds.value.unshift({
    isCustom: true,
    dishId: null,
    name,
    price_cent: priceCent,
    qty: qty > 0 ? qty : 1,
    remark: '',
    print_kitchen: 0
  })
  Object.assign(custom, { name: '', amount: '', qty: 1 })
  toast.success(`已加入临时菜品：${name}`)
  nextTick(() => customNameInput.value?.focus())
}

function changeQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) pendingAdds.value = pendingAdds.value.filter((i) => i !== row)
}

function removePending(row) {
  pendingAdds.value = pendingAdds.value.filter((i) => i !== row)
}

async function resetDraft() {
  mode.value = 'draft'
  activeOrder.value = null
  pendingAdds.value = []
  tableNo.value = ''
  peopleCount.value = 0
  remark.value = ''
  tickets.value = []
  ticketFailed.value = 0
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

// ─────────────────────────── 开单 / 加菜 ───────────────────────────

function buildItemsPayload(rows) {
  return rows.map((i) =>
    i.isCustom
      ? { isCustom: true, name: i.name, priceCent: i.price_cent, qty: i.qty }
      : { dishId: i.dishId, qty: i.qty, remark: i.remark }
  )
}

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
      items: buildItemsPayload(pendingAdds.value)
    })
    toast.success(`已开单 ${res.order.order_no}，${tableLabel(res.order)}，应收 ¥${yuan(res.summary.total_cent)}`)
    pendingAdds.value = []
    await loadOpenOrders()
    await openOrder(res.order.id)
    // 开单后立刻把首单送厨房（只出未打印部分）
    await sendKitchen({ label: '厨房单' })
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
      items: buildItemsPayload(pendingAdds.value)
    })
    const n = pendingAdds.value.length
    pendingAdds.value = []
    activeOrder.value = res
    await loadOpenOrders()
    toast.success(`已加菜 ${n} 项，现合计 ¥${yuan(res.summary.total_cent)}`)
    // 加菜必须单独送一张加菜单给厨房
    await sendKitchen({ types: ['ADD'], label: '加菜单' })
  } catch (err) {
    toast.fromError(err, '加菜失败：')
  } finally {
    busy.value = false
  }
}

// ─────────────────────────── 退菜 / 撤销退菜 ───────────────────────────

async function voidItem(row) {
  const remaining = Number(row.effective_qty ?? row.qty) || 0
  if (remaining <= 0) {
    toast.warn('该菜已全部退掉')
    return
  }
  const input = prompt(`退「${row.dish_name}」几份？（最多 ${remaining} 份）`, String(remaining))
  if (input === null) return
  const qty = Number(input)
  if (!Number.isInteger(qty) || qty <= 0 || qty > remaining) {
    toast.warn(`退菜份数必须是 1~${remaining} 的整数`)
    return
  }
  const reason = prompt('退菜原因（可留空）', '客人退菜')
  if (reason === null) return
  busy.value = true
  try {
    const res = await api.order.voidItem({
      orderId: activeOrder.value.order.id,
      itemId: row.id,
      qty,
      reason: reason.trim() || null,
      operatorId: session.operator?.id
    })
    activeOrder.value = res
    await loadOpenOrders()
    toast.success(`已退菜 ${qty} 份，现合计 ¥${yuan(res.summary.total_cent)}`)
    // 退菜也要单独送一张退菜单，通知厨房停做
    await sendKitchen({ types: ['VOID'], label: '退菜单' })
  } catch (err) {
    toast.fromError(err, '退菜失败：')
  } finally {
    busy.value = false
  }
}

async function unvoidItem(row) {
  if (!confirm(`撤销退菜「${row.dish_name}」${row.change_qty} 份？撤销后该菜数量会恢复。`)) return
  busy.value = true
  try {
    const res = await api.order.unvoidItem({
      orderId: activeOrder.value.order.id,
      voidItemId: row.id,
      operatorId: session.operator?.id
    })
    activeOrder.value = res
    await loadOpenOrders()
    toast.success('已撤销退菜')
  } catch (err) {
    toast.fromError(err, '撤销失败：')
  } finally {
    busy.value = false
  }
}

async function saveItemRemark(row) {
  try {
    const res = await api.order.setItemRemark({
      orderId: activeOrder.value.order.id,
      itemId: row.id,
      remark: row.remark
    })
    activeOrder.value = res
    toast.success('备注已保存')
  } catch (err) {
    toast.fromError(err, '保存备注失败：')
  }
}

// ─────────────────────────── 厨房单 ───────────────────────────

/** 本单已生成的厨房工单（含未打出的），补打以工单为单位 */
const tickets = ref([])
const ticketFailed = ref(0)

async function loadTickets() {
  if (mode.value !== 'edit' || !activeOrder.value) {
    tickets.value = []
    ticketFailed.value = 0
    return
  }
  try {
    const res = await api.print.ticketList({ orderId: activeOrder.value.order.id })
    tickets.value = res.rows
    ticketFailed.value = res.failed
  } catch {
    tickets.value = []
    ticketFailed.value = 0
  }
}

/**
 * 出厨房单（只出**还没出过**的内容）。
 *   types=['ADD'] / ['VOID'] → 只出加菜单 / 退菜单
 *   不传 types               → 出首单未打部分 + 未出单的加菜退菜
 * 主进程按打印机分单并落工单；RAW 失败会带回 content，此处用系统打印兜底。
 */
async function sendKitchen({ types, label }) {
  if (mode.value !== 'edit' || !activeOrder.value) return
  printing.value = label
  try {
    const orderId = activeOrder.value.order.id
    const res = types
      ? await api.print.kitchenChange({ orderId, changeType: types[0] })
      : await api.print.kitchen({ orderId })
    const contents = (res.tickets || [])
      .filter((t) => t.content)
      .map((t) => ({ content: t.content, title: t.printerName ? `${label}-${t.printerName}` : label }))
    if (contents.length) await printTextDocuments(contents)

    if (res.skipped) toast.info(res.message)
    else if (res.printed) toast.success(`${label}已送厨房（${res.tickets.length} 张）`)
    else toast.warn(res.message)
    if (res.failed) toast.warn(`有 ${res.failed} 张未打出，可在下方工单列表里补打`)

    await openOrder(orderId)
    await loadTickets()
  } catch (err) {
    toast.fromError(err, `${label}打印失败：`)
  } finally {
    printing.value = ''
  }
}

/** 补打指定工单：不改动任何业务数据，内容与当初出单一致 */
async function reprintTicket(ticket) {
  printing.value = `补打${ticket.ticket_no}`
  try {
    const res = await api.print.ticketReprint({
      ticketId: ticket.id,
      operatorId: session.operator?.id
    })
    if (res.content && res.fallback) {
      await printTextDocuments([{ content: res.content, title: `${res.label}-${res.ticketNo}` }])
      toast.warn(res.message || '已改用系统打印')
    } else if (res.printed) {
      toast.success(`已补打 ${res.ticketNo}`)
    } else {
      toast.warn(res.message || '补打未完成')
    }
    await loadTickets()
  } catch (err) {
    toast.fromError(err, '补打失败：')
  } finally {
    printing.value = ''
  }
}

// ─────────────────────────── 其它 ───────────────────────────

async function openOrder(id) {
  try {
    const detail = await api.order.detail(id)
    activeOrder.value = detail
    mode.value = 'edit'
    tableNo.value = detail.order.table_no || ''
    peopleCount.value = detail.order.people_count || 0
    remark.value = detail.order.remark || ''
    await loadTickets()
  } catch (err) {
    toast.fromError(err, '读取订单失败：')
  }
}

async function pickUpOrder(row) {
  pendingAdds.value = []
  await openOrder(row.id)
  toast.info(`已取单：${row.order_no}（${tableLabel(row)}）`)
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
  if (e.key === 'F3') {
    e.preventDefault()
    customNameInput.value?.focus()
  }
  if (e.key === 'Escape' && mode.value === 'edit') resetDraft()
}

let offOrderChanged = null

onMounted(async () => {
  await loadMenu()
  await loadOpenOrders()
  // 支持从其它页面带 orderId 跳进来直接取单（如"从订单列表去点单加菜"）
  const preset = Number(route.query.orderId)
  if (preset) {
    try {
      await openOrder(preset)
    } catch {
      toast.warn('指定订单不可改（可能已结账或作废）')
    }
  }
  nextTick(() => scanInput.value?.focus())
  window.addEventListener('keydown', onKeydown)
  offOrderChanged = api.on('orderChanged', () => loadOpenOrders())
})

onUnmounted(() => {
  window.removeEventListener('keydown', onKeydown)
  offOrderChanged?.()
})

// 路由上带新的 orderId 时自动取单（同一页面内切换订单不会重新挂载组件）
watch(
  () => route.query.orderId,
  async (val) => {
    const id = Number(val)
    if (!id || id === activeOrder.value?.order?.id) return
    try {
      await openOrder(id)
    } catch {
      /* 订单已不可改时保持当前单 */
    }
  }
)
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

      <!-- 临时菜品：置顶，F3 直达 -->
      <div class="panel custom">
        <div class="row">
          <span class="tag orange">临时菜品</span>
          <span class="muted small">菜单里没有的菜，手输名称与金额（不进厨房单）</span>
        </div>
        <div class="row">
          <input ref="customNameInput" v-model="custom.name" class="grow" placeholder="菜名（F3）" />
          <input v-model="custom.amount" class="amt ime-off" placeholder="金额" />
          <input v-model.number="custom.qty" type="number" min="1" class="qty ime-off" />
          <button class="btn primary" @click="addCustomDish">加入</button>
        </div>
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
        <span v-if="mode === 'edit' && pendingChangeCount" class="tag orange">
          有 {{ pendingChangeCount }} 条变更未出单
        </span>
        <span v-if="mode === 'edit' && ticketFailed" class="tag red">{{ ticketFailed }} 张厨房单未打出</span>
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
          <input v-model="tableNo" class="tinput ime-off" placeholder="或输入" @keyup.enter="saveOrderMeta" />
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
              <th style="width: 96px">操作</th>
            </tr>
          </thead>
          <tbody>
            <!-- ① 原始明细（含临时菜品，已置顶） -->
            <template v-if="mode === 'edit'">
              <tr v-for="it in normalItems" :key="`n-${it.id}`" class="saved">
                <td>
                  <span v-if="it.is_custom" class="tag orange">临时</span>
                  {{ it.dish_name }}
                  <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
                  <span v-if="it.voided_qty > 0" class="tag red">已退 {{ it.voided_qty }}</span>
                  <span v-else-if="it.printed_qty > 0" class="tag green">已出厨房</span>
                  <input
                    v-if="!it.is_custom"
                    v-model="it.remark"
                    class="remark"
                    placeholder="备注：少辣 / 免葱"
                    @blur="saveItemRemark(it)"
                  />
                </td>
                <td>
                  {{ it.qty }}
                  <span v-if="it.voided_qty > 0" class="muted small">→ 有效 {{ it.effective_qty }}</span>
                </td>
                <td class="mono">{{ yuan(it.effective_amount_cent) }}</td>
                <td>
                  <button class="btn sm danger" :disabled="it.effective_qty <= 0" @click="voidItem(it)">退菜</button>
                </td>
              </tr>

              <!-- ② 加菜（订单下方额外列出） -->
              <tr v-for="it in addedItems" :key="`a-${it.id}`" class="added">
                <td>
                  <span class="tag orange">加菜</span>
                  <span v-if="it.is_custom" class="tag orange">临时</span>
                  {{ it.dish_name }}
                  <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
                  <span v-if="it.printed_ticket_id" class="tag green">已出单</span>
                  <span v-else class="tag red">未出单</span>
                </td>
                <td>+{{ it.change_qty }}</td>
                <td class="mono">{{ yuan(it.effective_amount_cent) }}</td>
                <td>
                  <button class="btn sm danger" @click="voidItem(it)">退菜</button>
                </td>
              </tr>

              <!-- ③ 退菜留痕（不删除原行，额外标明） -->
              <tr v-for="it in voidedItems" :key="`v-${it.id}`" class="voided">
                <td>
                  <span class="tag red">退菜</span>
                  <span class="strike">{{ it.dish_name }}</span>
                  <span v-if="it.remark" class="muted">（{{ it.remark }}）</span>
                  <span v-if="it.printed_ticket_id" class="tag green">已出单</span>
                  <span v-else class="tag red">未出单</span>
                </td>
                <td class="red">-{{ it.change_qty }}</td>
                <td class="mono muted">-{{ yuan(it.amount_cent) }}</td>
                <td>
                  <button class="btn sm" @click="unvoidItem(it)">撤销退菜</button>
                </td>
              </tr>
            </template>

            <!-- 待落库的新增（含临时菜品，置顶显示） -->
            <tr v-for="row in pendingAdds" :key="`p-${row.name}-${row.price_cent}-${row.qty}`" class="draft">
              <td>
                <span v-if="row.isCustom" class="tag orange">临时</span>
                <span v-if="mode === 'edit'" class="tag blue">待加</span>
                {{ row.name }}
                <input v-if="!row.isCustom" v-model="row.remark" class="remark" placeholder="备注：少辣 / 免葱" />
              </td>
              <td>
                <div class="qty">
                  <button class="btn sm" @click="changeQty(row, -1)">－</button>
                  <span>{{ row.qty }}</span>
                  <button class="btn sm" @click="changeQty(row, 1)">＋</button>
                </div>
              </td>
              <td class="mono">{{ yuan(row.price_cent * row.qty) }}</td>
              <td><button class="btn sm" @click="removePending(row)">移除</button></td>
            </tr>

            <tr v-if="!orderItems.length && !pendingAdds.length">
              <td colspan="4" class="muted" style="text-align: center; padding: 24px">
                点击左侧菜品、临时菜品或用扫码枪添加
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

        <!-- 厨房工单：补打以工单为单位，未打出的单在这里看得见 -->
        <div v-if="mode === 'edit' && tickets.length" class="tickets">
          <div class="row">
            <span class="muted small">厨房工单（{{ tickets.length }}）</span>
            <span v-if="ticketFailed" class="tag red">{{ ticketFailed }} 张未打出</span>
            <span v-else class="tag green">全部已打出</span>
          </div>
          <div class="ticket-list">
            <div v-for="t in tickets" :key="t.id" class="ticket-row" :class="{ bad: t.needReprint }">
              <span class="tag" :class="t.ticket_type === 'ADD' ? 'orange' : t.ticket_type === 'VOID' ? 'red' : 'blue'">
                {{ t.label }}
              </span>
              <span class="mono small">{{ t.ticket_no }}</span>
              <span class="muted tiny">{{ t.printer_name || '未配打印机' }}</span>
              <span class="muted tiny">{{ t.item_count }} 件</span>
              <span v-if="t.needReprint" class="tag red">未打出</span>
              <div class="grow"></div>
              <span class="muted tiny">{{ (t.created_at || '').slice(11, 16) }}</span>
              <button class="btn sm" :disabled="!!printing" @click="reprintTicket(t)">补打</button>
            </div>
          </div>
        </div>

        <div class="row wrap">
          <template v-if="mode === 'edit'">
            <button class="btn" :disabled="busy || !pendingAdds.length" @click="saveAdditions">
              保存加菜（{{ pendingAdds.length }}）
            </button>
            <button class="btn" :disabled="printing === '加菜单'" @click="sendKitchen({ types: ['ADD'], label: '加菜单' })">
              打加菜单
            </button>
            <button class="btn" :disabled="printing === '退菜单'" @click="sendKitchen({ types: ['VOID'], label: '退菜单' })">
              打退菜单
            </button>
            <button class="btn" :disabled="!!printing" @click="sendKitchen({ label: '厨房单' })">
              送未出过的单
            </button>
            <button class="btn danger" @click="cancelOrder">作废整单</button>
            <div class="grow"></div>
            <button class="btn primary" @click="goCashier">去收银 →</button>
          </template>
          <template v-else>
            <button class="btn primary block" :disabled="busy || !pendingAdds.length" @click="createOrder">
              {{ busy ? '开单中…' : '确认开单（挂单并送厨房）' }}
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
            <span v-if="o.add_count" class="tag orange">加{{ o.add_count }}</span>
            <span v-if="o.void_count" class="tag red">退{{ o.void_count }}</span>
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
  grid-template-columns: 1fr 480px 270px;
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
.scan-bar input,
.custom input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 8px 10px;
  outline: none;
}
.scan-bar input:focus,
.custom input:focus {
  border-color: var(--c-primary);
}
.search {
  width: 150px;
}
.custom {
  padding: 10px;
  display: flex;
  flex-direction: column;
  gap: 8px;
  background: #fffdf7;
  border-color: #f3d9a8;
}
.custom .amt {
  width: 90px;
}
.custom .qty {
  width: 62px;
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
  flex-wrap: wrap;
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
.cart tr.added td {
  background: #fff8ef;
}
.cart tr.voided td {
  background: #fdf4f3;
  color: var(--c-text-dim);
}
.cart tr.draft td {
  background: #f4f8ff;
}
.strike {
  text-decoration: line-through;
}
.red {
  color: var(--c-danger);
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
.foot .wrap {
  flex-wrap: wrap;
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
/* 厨房工单列表 */
.tickets {
  border-top: 1px dashed var(--c-border);
  padding-top: 8px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.ticket-list {
  max-height: 132px;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.ticket-row {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 4px 8px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: #fafbfc;
}
.ticket-row.bad {
  border-color: #f0b4ad;
  background: #fdf4f3;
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
  display: flex;
  gap: 4px;
  align-items: center;
}
</style>

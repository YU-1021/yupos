<script setup>
/**
 * 订单详情页（改单工作台）。
 *
 * 只做一件事：把"这张单"处理明白 —— 加菜、退菜、出单到厨房、改桌号、作废、去收银。
 * 与点单页的分工：点单页负责"把菜选对"，本页负责"把这张单管到位"。
 *
 * 明细展示、按钮收敛都在 OrderDetailPanel 里，本页只做数据与动作编排。
 */
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { useKitchen } from '../composables/useKitchen.js'
import OrderDetailPanel from '../components/order/OrderDetailPanel.vue'
import MenuBrowser from '../components/order/MenuBrowser.vue'
import { printTextDocuments } from '../utils/printWindow.js'

const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()
const kitchen = useKitchen()
// 顶层解构，模板里才能自动解包 ref
const { tickets: kitchenTickets, failedCount: kitchenFailed, busyLabel: kitchenBusy } = kitchen

const orderId = computed(() => Number(route.params.id))
const detail = ref(null)
const additions = ref([])
const busy = ref(false)
const adding = ref(false)
let addKey = 0

const needsTable = computed(() => !detail.value?.order?.table_no)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

async function load() {
  try {
    detail.value = await api.order.detail(orderId.value)
    await kitchen.loadTickets(orderId.value)
  } catch (err) {
    toast.fromError(err, '读取订单失败：')
    router.replace({ name: 'order' })
  }
}

// ─────────────────────────── 加菜（先攒在本地，保存时才落库） ───────────────────────────

function pickDish(dish) {
  const hit = additions.value.find((r) => !r.isCustom && r.dishId === dish.id)
  if (hit) hit.qty += 1
  else
    additions.value.push({
      key: ++addKey,
      dishId: dish.id,
      name: dish.name,
      price_cent: dish.price_cent,
      qty: 1,
      remark: '',
      isCustom: false
    })
}

function changeAdditionQty(row, delta) {
  row.qty += delta
  if (row.qty <= 0) additions.value = additions.value.filter((r) => r !== row)
}

function removeAdditionRow(row) {
  additions.value = additions.value.filter((r) => r !== row)
}

async function saveAdditions() {
  if (!additions.value.length) return
  busy.value = true
  try {
    const res = await api.order.addItems({
      orderId: orderId.value,
      items: additions.value.map((r) =>
        r.isCustom
          ? { isCustom: true, name: r.name, priceCent: r.price_cent, qty: r.qty }
          : { dishId: r.dishId, qty: r.qty, remark: r.remark || null }
      )
    })
    detail.value = res
    const n = additions.value.length
    additions.value = []
    adding.value = false
    toast.success(`已加菜 ${n} 项，现合计 ¥${yuan(res.summary.total_cent)}`)
    await load()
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
    detail.value = await api.order.voidItem({
      orderId: orderId.value,
      itemId: row.id,
      qty,
      reason: reason.trim() || null,
      operatorId: session.operator?.id
    })
    toast.success(`已退菜 ${qty} 份，现合计 ¥${yuan(detail.value.summary.total_cent)}`)
    // 退菜要单独通知厨房停做
    await kitchen.sendKitchen({ orderId: orderId.value, types: ['VOID'], label: '退菜单', operatorId: session.operator?.id })
  } catch (err) {
    toast.fromError(err, '退菜失败：')
  } finally {
    busy.value = false
  }
}

async function unvoidItem(row) {
  if (!confirm(`撤销退菜「${row.dish_name}」${row.change_qty} 份？数量会恢复。`)) return
  busy.value = true
  try {
    detail.value = await api.order.unvoidItem({
      orderId: orderId.value,
      voidItemId: row.id,
      operatorId: session.operator?.id
    })
    toast.success('已撤销退菜')
  } catch (err) {
    toast.fromError(err, '撤销失败：')
  } finally {
    busy.value = false
  }
}

async function saveItemRemark(payload) {
  try {
    detail.value = await api.order.setItemRemark({
      orderId: orderId.value,
      itemId: payload.item.id,
      remark: payload.remark
    })
    toast.success('备注已保存')
  } catch (err) {
    toast.fromError(err, '保存备注失败：')
  }
}

// ─────────────────────────── 出单 / 桌号 / 作废 ───────────────────────────

/** 出单到厨房：只出未出过的内容（系统内部按加菜/退菜拆成不同抬头） */
async function sendKitchen() {
  busy.value = true
  try {
    await kitchen.sendKitchen({
      orderId: orderId.value,
      label: '厨房单',
      operatorId: session.operator?.id
    })
    await load()
  } finally {
    busy.value = false
  }
}

async function updateMeta(payload) {
  try {
    detail.value = await api.order.update({ id: orderId.value, ...payload })
    toast.success('已保存')
  } catch (err) {
    toast.fromError(err, '保存失败：')
  }
}

async function cancelOrder() {
  const reason = prompt('作废原因（必填）')
  if (!reason || !reason.trim()) return
  try {
    detail.value = await api.order.cancel({
      id: orderId.value,
      operatorId: session.operator?.id,
      reason: reason.trim()
    })
    toast.success('已作废')
    router.replace({ name: 'order' })
  } catch (err) {
    toast.fromError(err, '作废失败：')
  }
}

async function printReceipt() {
  try {
    const res = await api.print.receipt({ orderId: orderId.value })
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

function goCashier() {
  router.push({ name: 'cashier', query: { orderId: String(orderId.value) } })
}

function onMore(action) {
  if (action === 'addDish') {
    adding.value = true
    return
  }
  // 详情面板「更多」菜单抛出的动作名
  if (action === 'print-receipt') printReceipt()
  if (action === 'cancel-order') cancelOrder()
}

let offOrderChanged = null

onMounted(async () => {
  await load()
  offOrderChanged = api.on('orderChanged', (e) => {
    if (e?.orderId === orderId.value) load()
  })
})

onUnmounted(() => offOrderChanged?.())
</script>

<template>
  <div v-if="detail" class="detail-page" :class="{ solo: !adding }">
    <!-- 左：订单详情 -->
    <div class="panel main">
      <div v-if="needsTable" class="warn-bar">
        这张单还没选桌号，收银员容易送错桌 —— 请在下方选好桌号再出单
      </div>

      <OrderDetailPanel
        :detail="detail"
        view="order"
        :additions="additions"
        :tickets="kitchenTickets"
        :failed-tickets="kitchenFailed"
        :printing-label="kitchenBusy"
        :busy="busy"
        @void-item="voidItem"
        @unvoid-item="unvoidItem"
        @save-item-remark="saveItemRemark"
        @change-addition-qty="changeAdditionQty"
        @remove-addition-row="removeAdditionRow"
        @save-additions="saveAdditions"
        @send-kitchen="sendKitchen"
        @reprint-ticket="(t) => kitchen.reprint(t, session.operator?.id)"
        @update-meta="updateMeta"
        @cancel-order="cancelOrder"
        @go-cashier="goCashier"
        @print-receipt="printReceipt"
        @open-more="onMore"
      />
    </div>

    <!-- 右：加菜用菜单（点"加菜"才展开） -->
    <div v-if="adding" class="panel side">
      <div class="row">
        <strong class="small">选择要加的菜</strong>
        <div class="grow"></div>
        <button class="btn sm" @click="adding = false">收起</button>
      </div>
      <MenuBrowser @pick="pickDish" />
      <div class="row side-foot">
        <span class="muted small">待加 {{ additions.length }} 项</span>
        <div class="grow"></div>
        <button class="btn primary sm" :disabled="!additions.length || busy" @click="saveAdditions">
          保存加菜
        </button>
      </div>
    </div>
  </div>
  <div v-else class="muted" style="padding: 40px; text-align: center">加载中…</div>
</template>

<style scoped>
.detail-page {
  display: grid;
  grid-template-columns: 1fr 380px;
  gap: 12px;
  height: 100%;
}
.detail-page.solo {
  grid-template-columns: 1fr;
}
.main {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 14px;
  min-height: 0;
}
.side {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  min-height: 0;
}
.side-foot {
  border-top: 1px solid var(--c-border);
  padding-top: 8px;
}
.warn-bar {
  background: #fdf3e3;
  color: var(--c-warn);
  border-radius: var(--radius);
  padding: 8px 12px;
  font-size: 13px;
}
.small {
  font-size: 13px;
}
</style>

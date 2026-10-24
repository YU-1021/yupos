<script setup>
/**
 * 订单详情页（改单工作台）。
 *
 * 只做一件事：把"这张单"处理明白 —— 加菜、退菜、出单到厨房、改桌号、作废、去收银。
 * 与点单页的分工：点单页负责"把菜选对"，本页负责"把这张单管到位"。
 *
 * 明细展示、按钮收敛都在 OrderDetailPanel 里，本页只做数据与动作编排。
 */
import { computed, onMounted, onUnmounted, reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'
import { useKitchen } from '../composables/useKitchen.js'
import OrderDetailPanel from '../components/order/OrderDetailPanel.vue'
import MenuBrowser from '../components/order/MenuBrowser.vue'
import InputDialog from '../components/InputDialog.vue'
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

/**
 * 退菜分两步：先选份数，再填原因。
 * 注意：**不能用 window.prompt**——Electron 渲染进程不支持，会抛
 * "prompt() is not supported."，表现为点了没反应。统一走 InputDialog。
 * 两步各自独立的 open 标记，避免两个弹窗互相牵连。
 */
const voidDlg = reactive({
  qtyOpen: false,
  reasonOpen: false,
  row: null,
  remaining: 0,
  qty: 1,
  reason: '客人退菜'
})

function voidItem(row) {
  const remaining = Number(row.effective_qty ?? row.qty) || 0
  if (remaining <= 0) {
    toast.warn('该菜已全部退掉')
    return
  }
  voidDlg.row = row
  voidDlg.remaining = remaining
  voidDlg.qty = remaining
  voidDlg.reason = '客人退菜'
  voidDlg.qtyOpen = true
}

function onVoidQty(qty) {
  const remaining = voidDlg.remaining || 1
  if (!Number.isInteger(qty) || qty <= 0 || qty > remaining) {
    toast.warn(`退菜份数必须是 1~${remaining} 的整数`)
    return
  }
  voidDlg.qty = qty
  voidDlg.reasonOpen = true
}

async function onVoidReason(reason) {
  const row = voidDlg.row
  const qty = voidDlg.qty
  if (!row) return
  busy.value = true
  try {
    detail.value = await api.order.voidItem({
      orderId: orderId.value,
      itemId: row.id,
      qty,
      reason: reason?.trim() || null,
      operatorId: session.operator?.id
    })
    // 这里**刻意不自动出单**：退菜只落库，是否送厨房由操作员点「出单到厨房」决定。
    // 自动出纸会让"没点却打了"成为常态（真实反馈过），
    // 而且当顾客只是改口、事后又撤销退菜时，那张退菜单就白打了。
    // 因此成功提示里明确告诉他下一步该点哪里。
    toast.success(
      `已退菜 ${qty} 份，现合计 ¥${yuan(detail.value.summary.total_cent)}；` +
        '需要通知厨房停做请点上方「出单到厨房」'
    )
  } catch (err) {
    toast.fromError(err, '退菜失败：')
  } finally {
    busy.value = false
  }
}

/** 撤销退菜：也用应用内弹窗（confirm 在个别环境会被禁用） */
const unvoidDlg = reactive({ open: false, row: null })

function unvoidItem(row) {
  unvoidDlg.row = row
  unvoidDlg.open = true
}

async function doUnvoid() {
  const row = unvoidDlg.row
  if (!row) return
  busy.value = true
  try {
    detail.value = await api.order.unvoidItem({
      orderId: orderId.value,
      voidItemId: row.id,
      operatorId: session.operator?.id
    })
    toast.success(`已撤销退菜「${row.dish_name}」${row.change_qty} 份`)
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

/**
 * 作废整单已从本页移除。
 *
 * 原因：收银员在点单详情页手上还端着菜，误点作废代价太大；
 * 而且这件事本质上需要"说明理由 + 有人负责"，属于审核动作。
 * 因此统一放在「订单管理」页（带原因输入），由店长/老板处理。
 */

/**
 * 打出菜单 / 加菜单：给顾客与服务员核对，**不含任何价格**。
 * 与「顾客小票」分开：小票只在结算后打（带价格与支付方式）。
 */
async function printSlip(slipType) {
  const label = slipType === 'ADD' ? '加菜单' : '出菜单'
  try {
    const res = await api.print.orderSlip({
      orderId: orderId.value,
      slipType,
      operatorId: session.operator?.id
    })
    if (res?.skipped) {
      toast.info(res.message || `没有需要打印的${label}`)
      return
    }
    if (res?.content && res?.fallback) {
      await printTextDocuments([{ content: res.content, title: label }])
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success(`${label}已打印（${res.itemCount || 0} 件，不含价格）`)
    } else {
      toast.warn(res?.message || `${label}打印未完成`)
    }
    // 加菜单打完后 slip_printed 会变，刷新一下让角标消失
    if (slipType === 'ADD') await load()
  } catch (err) {
    toast.fromError(err, `${label}打印失败：`)
  }
}

async function printReceipt() {
  try {
    const res = await api.print.receipt({ orderId: orderId.value })
    if (res?.content) {
      await printTextDocuments([{ content: res.content, title: '顾客小票' }])
      toast.warn(res.message || '已改用系统打印')
    } else if (res?.printed) {
      toast.success('顾客小票已打印')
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

/** 展开加菜用的菜单面板（详情面板不再有"更多"折叠菜单） */
function openAddDish() {
  adding.value = true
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
        @add-dish="openAddDish"
        @go-cashier="goCashier"
        @print-receipt="printReceipt"
        @print-slip="printSlip"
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

    <!-- 应用内弹窗：Electron 不支持 window.prompt，输入一律走这里 -->
    <InputDialog
      v-model="voidDlg.qtyOpen"
      title="退菜份数"
      :label="voidDlg.row ? `「${voidDlg.row.dish_name}」最多可退 ${voidDlg.remaining} 份` : ''"
      type="number"
      :chips="Array.from({ length: Math.min(voidDlg.remaining || 1, 6) }, (_, i) => i + 1)"
      :default-value="voidDlg.qty"
      confirm-text="下一步"
      @confirm="onVoidQty"
    />
    <InputDialog
      v-model="voidDlg.reasonOpen"
      title="退菜原因"
      label="可留空；会记入退菜留痕，便于追溯"
      placeholder="如：客人等太久 / 上错菜"
      :default-value="voidDlg.reason"
      :required="false"
      confirm-text="确认退菜"
      @confirm="onVoidReason"
    />
    <InputDialog
      v-model="unvoidDlg.open"
      title="撤销退菜"
      :label="unvoidDlg.row ? `把「${unvoidDlg.row.dish_name}」的 ${unvoidDlg.row.change_qty} 份恢复回来` : ''"
      default-value="确认撤销"
      confirm-text="撤销退菜"
      @confirm="doUnvoid"
    />
  </div>
  <div v-else class="muted" style="padding: 40px; text-align: center">加载中…</div>
</template>

<style scoped>
.detail-page {
  display: grid;
  grid-template-columns: 1fr 380px;
  gap: var(--sp-3);
  height: 100%;
}
.detail-page.solo {
  grid-template-columns: 1fr;
}
.main {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  padding: var(--sp-4);
  min-height: 0;
}
.side {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  padding: var(--sp-3);
  min-height: 0;
}
.side-foot {
  border-top: 1px solid var(--c-border);
  padding-top: var(--sp-2);
}
.warn-bar {
  background: var(--c-warn-dim);
  color: var(--c-warn);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-3);
  font-size: 13px;
}
/* .small 用全局样式 */
</style>

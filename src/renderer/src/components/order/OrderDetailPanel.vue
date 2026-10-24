<script setup>
/**
 * 订单详情面板（点单页与收银页共用）。
 *
 * 设计原则：
 *   · 明细只在这里展示一次，收银页复用同一份外观，避免两处各写一套金额逻辑
 *   · 操作按钮**按订单状态收敛**：主操作最多两个，其余收进「更多 ▾」
 *   · 加菜单/退菜单在系统内部仍是两张单，但界面上合并为「出单到厨房」——
 *     收银员不需要区分，只要知道"有变更要送厨房"
 *
 * 是展示 + 轻交互组件：数据由外部传入，所有写操作通过事件抛出，
 * 这样收银页可以在不改动本组件的前提下追加结算面板。
 */
import { computed, ref, watch } from 'vue'
import CartPanel from './CartPanel.vue'
import KitchenTicketsPanel from './KitchenTicketsPanel.vue'

const props = defineProps({
  /** 订单详情（order / items / groups / summary） */
  detail: { type: Object, required: true },
  /** 'order' 点单视角（能改单/出单）；'cashier' 收银视角（只收款） */
  view: { type: String, default: 'order' },
  /** 加菜草稿：待保存的新菜 */
  additions: { type: Array, default: () => [] },
  tickets: { type: Array, default: () => [] },
  failedTickets: { type: Number, default: 0 },
  printingLabel: { type: String, default: '' },
  busy: { type: Boolean, default: false },
  tablePresets: { type: Array, default: () => Array.from({ length: 12 }, (_, i) => String(i + 1)) }
})

const emit = defineEmits([
  'void-item',
  'unvoid-item',
  'save-item-remark',
  'change-addition-qty',
  'remove-addition-row',
  'save-additions',
  'send-kitchen',
  'reprint-ticket',
  'update-meta',
  'cancel-order',
  'go-cashier',
  'print-receipt',
  'open-more'
])

const moreOpen = ref(false)
const tableNo = ref('')
const peopleCount = ref(0)
const remark = ref('')
const metaDirty = ref(false)

const order = computed(() => props.detail?.order || {})
const summary = computed(() => props.detail?.summary || {})
const isPending = computed(() => order.value.status === 'PENDING')

/** 未出过厨房单的变更条数（用于"出单到厨房"角标） */
const pendingKitchenCount = computed(() => {
  const items = props.detail?.items || []
  const changes = items.filter((i) => i.change_type !== 'NORMAL' && !i.printed_ticket_id).length
  const firstOrder = items.filter(
    (i) => i.change_type === 'NORMAL' && !i.is_custom && Number(i.printed_qty || 0) < Number(i.qty || 0)
  ).length
  return changes + firstOrder
})

const additionCount = computed(() => (props.additions || []).length)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

function syncMeta() {
  tableNo.value = order.value.table_no || ''
  peopleCount.value = order.value.people_count || 0
  remark.value = order.value.remark || ''
  metaDirty.value = false
}

// 订单切换时同步桌号/人数/备注
watch(
  () => order.value.id,
  () => syncMeta(),
  { immediate: true }
)

function pickTable(t) {
  tableNo.value = tableNo.value === t ? '' : t
  metaDirty.value = true
}

function saveMeta() {
  emit('update-meta', {
    tableNo: tableNo.value || null,
    peopleCount: Number(peopleCount.value) || 0,
    remark: remark.value || null
  })
  metaDirty.value = false
}

defineExpose({ saveMeta, syncMeta })
</script>

<template>
  <div class="detail">
    <!-- 单头：桌号 + 单号 + 状态 -->
    <div class="row head">
      <strong class="big-table">{{ order.table_no || '打包' }}</strong>
      <span class="mono small muted">{{ order.order_no }}</span>
      <span class="tag" :class="isPending ? 'orange' : 'green'">
        {{ isPending ? '待收款' : '已收款' }}
      </span>
      <span v-if="order.people_count" class="muted small">{{ order.people_count }} 人</span>
      <div class="grow"></div>
      <span v-if="pendingKitchenCount" class="tag red">{{ pendingKitchenCount }} 项未出单</span>
      <span v-else-if="order.id" class="tag green">厨房已出单</span>
    </div>

    <!-- 桌号/人数/备注：点单视角可改 -->
    <div v-if="view === 'order' && isPending" class="meta">
      <div class="row wrap">
        <span class="muted small">桌号</span>
        <button
          v-for="t in tablePresets"
          :key="t"
          class="tbtn"
          :class="{ on: tableNo === t }"
          @click="pickTable(t)"
        >{{ t }}</button>
        <input v-model="tableNo" class="tinput ime-off" placeholder="或输入" @input="metaDirty = true" />
        <button class="btn sm" :class="{ primary: tableNo === '' }" @click="(tableNo = ''), (metaDirty = true)">
          打包带走
        </button>
        <span class="muted small">人数</span>
        <input v-model.number="peopleCount" type="number" min="0" class="tinput ime-off" @input="metaDirty = true" />
        <input v-model="remark" class="grow remark-input" placeholder="整单备注：一起上 / 分两桌" @input="metaDirty = true" />
        <button v-if="metaDirty" class="btn sm primary" @click="saveMeta">保存</button>
      </div>
    </div>

    <!-- 明细：唯一展示入口 -->
    <CartPanel
      mode="saved"
      :items="detail.items"
      :summary="summary"
      :additions="additions"
      @void-item="emit('void-item', $event)"
      @unvoid-item="emit('unvoid-item', $event)"
      @save-item-remark="emit('save-item-remark', $event)"
      @change-addition-qty="(row, d) => emit('change-addition-qty', row, d)"
      @remove-addition-row="emit('remove-addition-row', $event)"
    />

    <!-- 厨房工单：默认折叠，有没打出去的才展开 -->
    <KitchenTicketsPanel
      :tickets="tickets"
      :failed-count="failedTickets"
      :busy-label="printingLabel"
      @reprint="emit('reprint-ticket', $event)"
    />

    <!-- 操作区：按状态收敛 -->
    <div class="actions">
      <template v-if="isPending">
        <!-- 有未保存的加菜时，主操作是保存 -->
        <button
          v-if="additionCount"
          class="btn primary"
          :disabled="busy"
          @click="emit('save-additions')"
        >
          保存加菜（{{ additionCount }}）
        </button>
        <button
          v-else-if="view === 'order'"
          class="btn"
          :class="{ primary: pendingKitchenCount }"
          :disabled="busy || !!printingLabel || !pendingKitchenCount"
          @click="emit('send-kitchen')"
        >
          出单到厨房{{ pendingKitchenCount ? `（${pendingKitchenCount}）` : '' }}
        </button>

        <button v-if="view === 'order'" class="btn" @click="emit('open-more', 'addDish')">＋ 加菜</button>

        <!-- 收银视角：主操作是收款 -->
        <button v-if="view === 'cashier'" class="btn primary" :disabled="busy" @click="emit('go-cashier')">
          去收款 ¥{{ yuan(summary.total_cent) }}
        </button>

        <template v-if="view === 'order'">
          <div class="grow"></div>
          <button class="btn" :disabled="busy" @click="emit('go-cashier')">去收银 →</button>
          <div class="more">
            <button class="btn" @click="moreOpen = !moreOpen">更多 ▾</button>
            <div v-if="moreOpen" class="more-menu">
              <button
                class="more-item"
                :disabled="!!printingLabel || !pendingKitchenCount"
                @click="(moreOpen = false), emit('send-kitchen')"
              >重新出未出过的单</button>
              <button class="more-item" @click="(moreOpen = false), emit('print-receipt')">
                打顾客小票
              </button>
              <button class="more-item danger" @click="(moreOpen = false), emit('cancel-order')">
                作废整单
              </button>
            </div>
          </div>
        </template>
      </template>

      <template v-else>
        <div class="grow"></div>
        <button class="btn" :disabled="busy" @click="emit('print-receipt')">打顾客小票</button>
        <button class="btn" :disabled="!!printingLabel || !pendingKitchenCount" @click="emit('send-kitchen')">
          补打未出的单
        </button>
      </template>
    </div>
  </div>
</template>

<style scoped>
.detail {
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
  height: 100%;
}
.head {
  padding-bottom: 8px;
  border-bottom: 1px solid var(--c-border);
  flex-wrap: wrap;
}
.big-table {
  font-size: 22px;
  color: var(--c-primary);
}
.meta {
  padding-bottom: 8px;
  border-bottom: 1px dashed var(--c-border);
}
.meta .row {
  gap: 6px;
}
.wrap {
  flex-wrap: wrap;
}
.tbtn {
  min-width: 32px;
  height: 30px;
  padding: 0 6px;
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
  width: 72px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 6px 8px;
}
.remark-input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 6px 8px;
  min-width: 160px;
}
.actions {
  display: flex;
  align-items: center;
  gap: 8px;
  border-top: 1px solid var(--c-border);
  padding-top: 10px;
  flex-wrap: wrap;
}
.more {
  position: relative;
}
.more-menu {
  position: absolute;
  right: 0;
  bottom: 36px;
  background: #fff;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  box-shadow: 0 6px 18px rgba(16, 24, 40, 0.12);
  display: flex;
  flex-direction: column;
  min-width: 168px;
  z-index: 10;
  overflow: hidden;
}
.more-item {
  border: none;
  background: transparent;
  text-align: left;
  padding: 9px 12px;
  font-size: 13px;
}
.more-item:hover:not(:disabled) {
  background: var(--c-primary-dim);
  color: var(--c-primary);
}
.more-item.danger:hover {
  background: #fdecea;
  color: var(--c-danger);
}
.more-item:disabled {
  opacity: 0.45;
  cursor: not-allowed;
}
</style>

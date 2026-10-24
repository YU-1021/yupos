<script setup>
/**
 * 明细清单（唯一展示入口）。
 *
 * 设计要点（针对"原行/加菜/退菜分三块太乱"）：
 *   · 所有有效菜品只在**一张清单**里，加菜带 `加` 标签，不再单独开区块
 *   · 退菜**折进原行**：数量显示 `2 → 1`；整行退掉则整行变灰划掉
 *   · 已退记录默认折叠成一行「已退 N 项 ▸」，需要查/撤销时才展开
 *   · 临时菜品带 `临时` 标签并显示在首位（服务端已置顶）
 *
 * 是纯展示组件：所有操作通过事件抛出，菜名/数量/金额都由外部传入，
 * 因此新建单、改单、收银三处可以共用同一份清单外观。
 */
import { computed, ref } from 'vue'

const props = defineProps({
  /** 'draft' 草稿车（可改数量、可删行）；'saved' 已落库单（只能退/撤销退） */
  mode: { type: String, default: 'saved' },
  /** 草稿行：{ key, name, price_cent, qty, remark, isCustom } */
  draftRows: { type: Array, default: () => [] },
  /** 已落库明细（含 change_type / effective_qty / voided_qty / printed_ticket_id） */
  items: { type: Array, default: () => [] },
  /** 服务端汇总（有效金额/件数） */
  summary: { type: Object, default: () => ({}) },
  /** 加菜草稿（已落库单上待保存的新菜） */
  additions: { type: Array, default: () => [] },
  showRemarkInput: { type: Boolean, default: true }
})

const emit = defineEmits([
  'change-qty',
  'remove-draft',
  'remove-addition',
  'void-item',
  'unvoid-item',
  'save-item-remark',
  'change-addition-qty',
  'remove-addition-row'
])

/** 已退记录是否展开 */
const showVoided = ref(false)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

/** 有效菜品：原始行（含临时）+ 加菜行；退菜行不在此列 */
const liveRows = computed(() => {
  if (props.mode === 'draft') {
    return props.draftRows.map((r) => ({
      key: `d-${r.key}`,
      name: r.name,
      qty: r.qty,
      price_cent: r.price_cent,
      amount_cent: r.price_cent * r.qty,
      remark: r.remark,
      isCustom: r.isCustom,
      isAddition: false,
      raw: r
    }))
  }
  const normal = (props.items || []).filter((i) => i.change_type === 'NORMAL')
  const added = (props.items || []).filter((i) => i.change_type === 'ADD')
  const rows = [...normal, ...added].map((i) => ({
    key: `s-${i.id}`,
    id: i.id,
    name: i.dish_name,
    qty: i.effective_qty,
    originalQty: i.qty,
    voidedQty: i.voided_qty || 0,
    price_cent: i.price_cent,
    amount_cent: i.effective_amount_cent,
    remark: i.remark,
    isCustom: !!i.is_custom,
    isAddition: i.change_type === 'ADD',
    changeQty: i.change_qty,
    printedTicketId: i.printed_ticket_id,
    raw: i
  }))
  // 加菜草稿（还没保存的新菜）
  for (const a of props.additions || []) {
    rows.push({
      key: `a-${a.key}`,
      name: a.name,
      qty: a.qty,
      price_cent: a.price_cent,
      amount_cent: a.price_cent * a.qty,
      remark: a.remark,
      isCustom: a.isCustom,
      isAddition: true,
      isDraftAddition: true,
      raw: a
    })
  }
  return rows
})

const voidedRows = computed(() =>
  (props.items || []).filter((i) => i.change_type === 'VOID')
)

const totalCent = computed(() => {
  if (props.mode === 'draft') {
    return (props.draftRows || []).reduce((s, r) => s + r.price_cent * r.qty, 0)
  }
  const base = Number(props.summary?.total_cent || 0)
  const add = (props.additions || []).reduce((s, r) => s + r.price_cent * r.qty, 0)
  return base + add
})

const qtyTotal = computed(() => liveRows.value.reduce((s, r) => s + (Number(r.qty) || 0), 0))
</script>

<template>
  <div class="cart-panel">
    <!-- 顶部插槽：新建单时放桌号快选，加菜时不放 -->
    <slot name="head" />

    <div class="cart">
      <table class="grid">
        <thead>
          <tr>
            <th>菜品</th>
            <th style="width: 104px">数量</th>
            <th style="width: 84px">金额</th>
            <th style="width: 72px">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in liveRows" :key="row.key" :class="{ addition: row.isAddition && !row.isDraftAddition, draft: row.isDraftAddition, voided: row.qty <= 0 }">
            <td>
              <span v-if="row.isCustom" class="tag orange">临时</span>
              <span v-if="row.isAddition && !row.isDraftAddition" class="tag blue">加</span>
              <span v-if="row.isDraftAddition" class="tag blue">待加</span>
              <span :class="{ strike: row.qty <= 0 }">{{ row.name }}</span>
              <span v-if="row.remark" class="muted small">（{{ row.remark }}）</span>
              <span v-if="row.isAddition && !row.isDraftAddition && !row.printedTicketId" class="tag red">未出单</span>

              <!-- 草稿/加菜备注可编辑；已落库行失焦即存 -->
              <input
                v-if="showRemarkInput && (mode === 'draft' || row.isDraftAddition)"
                :value="row.raw.remark"
                class="remark"
                placeholder="备注：少辣 / 免葱"
                @input="row.raw.remark = $event.target.value"
              />
              <input
                v-else-if="showRemarkInput && !row.isCustom"
                :value="row.remark"
                class="remark"
                placeholder="备注"
                @change="emit('save-item-remark', { item: row.raw, remark: $event.target.value })"
              />
            </td>

            <td>
              <!-- 草稿/待加：可增减 -->
              <div v-if="mode === 'draft' || row.isDraftAddition" class="qty">
                <button
                  class="btn sm"
                  @click="row.isDraftAddition ? emit('change-addition-qty', row.raw, -1) : emit('change-qty', row.raw, -1)"
                >－</button>
                <span>{{ row.qty }}</span>
                <button
                  class="btn sm"
                  @click="row.isDraftAddition ? emit('change-addition-qty', row.raw, 1) : emit('change-qty', row.raw, 1)"
                >＋</button>
              </div>
              <!-- 已落库：只读，退过菜的显示 原量 → 有效量 -->
              <div v-else>
                <span v-if="row.voidedQty > 0">
                  <span class="muted">{{ row.originalQty }} →</span>
                  <strong>{{ row.qty }}</strong>
                </span>
                <span v-else>{{ row.qty }}</span>
              </div>
            </td>

            <td class="mono">{{ yuan(row.amount_cent) }}</td>

            <td>
              <template v-if="mode === 'draft'">
                <button class="btn sm" @click="emit('remove-draft', row.raw)">移除</button>
              </template>
              <template v-else-if="row.isDraftAddition">
                <button class="btn sm" @click="emit('remove-addition-row', row.raw)">移除</button>
              </template>
              <template v-else>
                <button
                  class="btn sm danger"
                  :disabled="row.qty <= 0"
                  @click="emit('void-item', row.raw)"
                >退菜</button>
              </template>
            </td>
          </tr>

          <tr v-if="!liveRows.length">
            <td colspan="4" class="muted empty-cell">
              {{ mode === 'draft' ? '点击左侧菜品或使用扫码枪添加' : '本单暂无菜品' }}
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <!-- 已退记录：默认折叠，避免干扰主流程 -->
    <div v-if="mode === 'saved' && voidedRows.length" class="voided-fold">
      <button class="fold-head" @click="showVoided = !showVoided">
        <span class="tag red">已退 {{ voidedRows.length }} 项</span>
        <span class="muted small">合计 -{{ yuan(voidedRows.reduce((s, r) => s + r.amount_cent, 0)) }}</span>
        <div class="grow"></div>
        <span class="muted small">{{ showVoided ? '收起 ▴' : '展开查看 / 撤销 ▾' }}</span>
      </button>
      <table v-if="showVoided" class="grid voided-table">
        <tbody>
          <tr v-for="v in voidedRows" :key="`v-${v.id}`">
            <td>
              <span class="strike">{{ v.dish_name }}</span>
              <span v-if="v.remark" class="muted small">（{{ v.remark }}）</span>
            </td>
            <td class="red" style="width: 104px">-{{ v.change_qty }}</td>
            <td class="mono muted" style="width: 84px">-{{ yuan(v.amount_cent) }}</td>
            <td style="width: 72px">
              <button class="btn sm" @click="emit('unvoid-item', v)">撤销</button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="cart-foot">
      <span class="muted small">共 {{ qtyTotal }} 件</span>
      <div class="grow"></div>
      <span class="muted">合计</span>
      <strong class="total">¥{{ yuan(totalCent) }}</strong>
    </div>
  </div>
</template>

<style scoped>
.cart-panel {
  display: flex;
  flex-direction: column;
  gap: var(--sp-2);
  min-height: 0;
  flex: 1;
}
.cart {
  flex: 1;
  min-height: 0;
  overflow: auto;
}
.cart tr.addition td {
  background: var(--c-row-add);
}
.cart tr.draft td {
  background: var(--c-primary-dim);
}
.cart tr.voided td {
  opacity: 0.5;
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
  padding: var(--sp-1) var(--sp-2);
  font-size: 12px;
  width: 100%;
  margin-top: 4px;
}
.qty {
  display: flex;
  gap: var(--sp-2);
  align-items: center;
}
.empty-cell {
  text-align: center;
  padding: var(--sp-6);
  color: var(--c-text-dim);
}
.voided-fold {
  border-top: 1px dashed var(--c-border);
}
.fold-head {
  width: 100%;
  display: flex;
  align-items: center;
  gap: var(--sp-2);
  background: transparent;
  border: none;
  padding: var(--sp-2) var(--sp-1);
}
.voided-table {
  background: var(--c-row-void);
  border-radius: var(--radius);
}
.cart-foot {
  display: flex;
  align-items: baseline;
  gap: var(--sp-2);
  border-top: 1px solid var(--c-border);
  padding-top: var(--sp-2);
}
.total {
  font-size: 24px;
  color: var(--c-danger);
}
</style>

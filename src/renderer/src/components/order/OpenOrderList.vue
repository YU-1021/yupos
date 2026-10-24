<script setup>
/**
 * 未结账订单列表（挂单）。
 * 按桌号显示、支持按桌号筛选，点一行交给父组件"取单"。
 */
import { computed, ref } from 'vue'

const props = defineProps({
  orders: { type: Array, default: () => [] },
  activeId: { type: Number, default: null },
  /** 是否显示顶部桌号快捷筛选 */
  showTableFilter: { type: Boolean, default: false },
  tablePresets: { type: Array, default: () => Array.from({ length: 12 }, (_, i) => String(i + 1)) }
})

const emit = defineEmits(['pick', 'refresh'])

const tableFilter = ref('')

const filtered = computed(() =>
  tableFilter.value ? props.orders.filter((o) => o.table_no === tableFilter.value) : props.orders
)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}
</script>

<template>
  <div class="open-orders">
    <div class="row">
      <span class="muted small">未结账（{{ filtered.length }}）</span>
      <div class="grow"></div>
      <button class="btn sm" @click="emit('refresh')">刷新</button>
    </div>

    <div v-if="showTableFilter" class="table-filter">
      <button class="tbtn" :class="{ on: tableFilter === '' }" @click="tableFilter = ''">全部</button>
      <button
        v-for="t in tablePresets"
        :key="t"
        class="tbtn"
        :class="{ on: tableFilter === t }"
        @click="tableFilter = tableFilter === t ? '' : t"
      >
        {{ t }}
      </button>
    </div>

    <div class="list">
      <button
        v-for="o in filtered"
        :key="o.id"
        class="order-item"
        :class="{ active: activeId === o.id }"
        @click="emit('pick', o)"
      >
        <div class="row">
          <strong class="table-no">{{ o.table_no || '打包' }}</strong>
          <span class="muted tiny mono">{{ o.order_no }}</span>
          <div class="grow"></div>
          <strong class="mono amount">¥{{ yuan(o.total_cent) }}</strong>
        </div>
        <div class="muted tiny ellipsis">{{ o.items_summary || '—' }}</div>
        <div class="muted tiny row">
          <span>{{ o.qty_total }} 件 · {{ o.operator_name || '—' }} · {{ (o.created_at || '').slice(11, 16) }}</span>
          <div class="grow"></div>
          <span v-if="o.add_count" class="tag orange">加{{ o.add_count }}</span>
          <span v-if="o.void_count" class="tag red">退{{ o.void_count }}</span>
        </div>
      </button>
      <div v-if="!filtered.length" class="muted small empty">
        {{ orders.length ? '该桌号暂无未结账订单' : '暂无未结账订单' }}
      </div>
    </div>
  </div>
</template>

<style scoped>
.open-orders {
  display: flex;
  flex-direction: column;
  gap: var(--sp-2);
  min-height: 0;
  flex: 1;
}
.table-filter {
  display: flex;
  flex-wrap: wrap;
  gap: var(--sp-1);
}
.tbtn {
  min-width: 30px;
  height: 28px;
  padding: 0 var(--sp-2);
  border: 1px solid var(--c-border);
  background: var(--c-panel);
  border-radius: var(--radius);
  font-weight: 600;
  font-size: 13px;
}
.tbtn.on {
  background: var(--c-primary);
  border-color: var(--c-primary);
  color: var(--c-panel);
}
.list {
  flex: 1;
  min-height: 0;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: var(--sp-2);
}
.order-item {
  text-align: left;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: var(--c-panel);
  padding: var(--sp-2) var(--sp-3);
  display: flex;
  flex-direction: column;
  gap: var(--sp-1);
}
.order-item:hover {
  border-color: var(--c-primary);
}
.order-item.active {
  border-color: var(--c-primary);
  background: var(--c-primary-dim);
}
.table-no {
  font-size: 16px;
  color: var(--c-primary);
}
.amount {
  color: var(--c-danger);
  font-size: 15px;
}
.ellipsis {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.tiny {
  font-size: 11px;
}
.empty {
  padding: var(--sp-4);
  text-align: center;
}
</style>

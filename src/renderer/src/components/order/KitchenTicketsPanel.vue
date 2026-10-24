<script setup>
/**
 * 厨房工单列表（默认折叠）。
 *
 * 收银员平时不需要看它——出单成功与否由「出单到厨房」按钮的提示负责。
 * 只有当有单**没打出去**、或需要重出某一张时，才展开这里逐张补打。
 * 补打按工单进行，完全不动业务数据。
 */
import { computed, ref } from 'vue'

const props = defineProps({
  tickets: { type: Array, default: () => [] },
  failedCount: { type: Number, default: 0 },
  busyLabel: { type: String, default: '' }
})

const emit = defineEmits(['reprint'])

// 有没打出去的单时默认展开，否则折叠
const expanded = ref(false)
const open = computed(() => expanded.value || props.failedCount > 0)

const TYPE_TAG = { NORMAL: 'blue', ADD: 'orange', VOID: 'red' }
</script>

<template>
  <div v-if="tickets.length" class="tickets">
    <button class="fold-head" @click="expanded = !expanded">
      <span class="muted small">厨房工单（{{ tickets.length }}）</span>
      <span v-if="failedCount" class="tag red">{{ failedCount }} 张未打出</span>
      <span v-else class="tag green">全部已打出</span>
      <div class="grow"></div>
      <span class="muted small">{{ open ? '收起 ▴' : '展开补打 ▾' }}</span>
    </button>

    <div v-if="open" class="ticket-list">
      <div v-for="t in tickets" :key="t.id" class="ticket-row" :class="{ bad: t.needReprint }">
        <span class="tag" :class="TYPE_TAG[t.ticket_type] || 'blue'">{{ t.label }}</span>
        <span class="mono tiny">{{ t.ticket_no }}</span>
        <span class="muted tiny ellipsis">{{ t.printer_name || '未配打印机' }}</span>
        <span class="muted tiny">{{ t.item_count }} 件</span>
        <span v-if="t.needReprint" class="tag red">未打出</span>
        <div class="grow"></div>
        <span class="muted tiny">{{ (t.created_at || '').slice(11, 16) }}</span>
        <button class="btn sm" :disabled="!!busyLabel" @click="emit('reprint', t)">补打</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.tickets {
  border-top: 1px dashed var(--c-border);
  padding-top: var(--sp-1);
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
.ticket-list {
  max-height: 140px;
  overflow: auto;
  display: flex;
  flex-direction: column;
  gap: var(--sp-1);
}
.ticket-row {
  display: flex;
  align-items: center;
  gap: var(--sp-2);
  padding: var(--sp-1) var(--sp-2);
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: var(--c-subtle);
}
.ticket-row.bad {
  border-color: var(--c-row-void-line);
  background: var(--c-row-void);
}
.tiny {
  font-size: var(--fs-xs);
}
.ellipsis {
  max-width: 110px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>

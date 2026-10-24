<script setup>
/**
 * 菜单浏览区：分类切换 + 搜索 + 菜品宫格（含扫码枪输入）。
 *
 * 只负责"选菜"这一件事，选中的菜通过 dish-picked 抛给父组件，
 * 因此新建单、加菜、收银快捷单都能复用同一个浏览区。
 */
import { computed, nextTick, onMounted, ref } from 'vue'
import api from '../../api/index.js'
import { useToastStore } from '../../stores/app.js'

const props = defineProps({
  /** 是否显示扫码枪输入框（默认显示） */
  showScan: { type: Boolean, default: true },
  /** 扫码命中后自动加入（父组件处理），这里只负责把 code 抛出去 */
  compact: { type: Boolean, default: false }
})

const emit = defineEmits(['pick', 'custom'])

const toast = useToastStore()

const categories = ref([])
const dishes = ref([])
const activeCategory = ref(null)
const keyword = ref('')
const scanBuffer = ref('')
const scanInput = ref(null)

const visibleDishes = computed(() => {
  const kw = keyword.value.trim()
  let list = dishes.value
  if (activeCategory.value) list = list.filter((d) => d.category_id === activeCategory.value)
  if (!kw) return list
  return list.filter((d) => d.name.includes(kw) || (d.code || '').includes(kw))
})

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

async function loadMenu() {
  const [catRes, dishRes] = await Promise.all([api.menu.categories(), api.menu.dishes({ onlyEnabled: true })])
  categories.value = catRes.rows
  dishes.value = dishRes.rows
  if (!activeCategory.value && categories.value.length) activeCategory.value = categories.value[0].id
}

/** 扫码枪：回车提交，先本地匹配助记码/菜名，再回主进程查 */
async function onScanEnter() {
  const code = scanBuffer.value.trim()
  scanBuffer.value = ''
  if (!code) return
  const exact = dishes.value.find((d) => d.code === code || d.name === code)
  if (exact) {
    emit('pick', exact)
    toast.success(`已加入：${exact.name}`)
    return
  }
  try {
    const res = await api.menu.lookupByCode(code)
    if (res?.row) {
      emit('pick', res.row)
      toast.success(`已加入：${res.row.name}`)
    } else {
      toast.warn(`未找到菜品：${code}`)
    }
  } catch (err) {
    toast.fromError(err)
  }
}

function focusScan() {
  nextTick(() => scanInput.value?.focus())
}

onMounted(loadMenu)

defineExpose({ loadMenu, focusScan, reload: loadMenu })
</script>

<template>
  <div class="menu-browser">
    <div v-if="showScan" class="panel scan-bar">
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
      <button v-for="d in visibleDishes" :key="d.id" class="dish" @click="emit('pick', d)">
        <span class="dish-name">{{ d.name }}</span>
        <span class="dish-price">¥{{ yuan(d.price_cent) }}</span>
        <span class="dish-meta muted">
          <span v-if="d.code" class="mono">{{ d.code }}</span>
          <span v-if="!d.print_kitchen" class="tag">不打印</span>
        </span>
      </button>
      <div v-if="!visibleDishes.length" class="muted empty">该分类下暂无菜品</div>
    </div>

    <slot />
  </div>
</template>

<style scoped>
.menu-browser {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  min-height: 0;
  flex: 1;
}
.scan-bar {
  padding: var(--sp-3);
  display: flex;
  gap: var(--sp-3);
  align-items: center;
}
.scan-bar input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-3);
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
  gap: var(--sp-2);
}
.dish-grid {
  flex: 1;
  min-height: 0;
  overflow: auto;
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(136px, 1fr));
  gap: var(--sp-3);
  align-content: start;
}
.dish {
  background: var(--c-panel);
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-3);
  text-align: left;
  display: flex;
  flex-direction: column;
  gap: var(--sp-2);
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
  gap: var(--sp-2);
  align-items: center;
  font-size: 12px;
}
.empty {
  grid-column: 1 / -1;
  text-align: center;
  padding: 40px;
}
</style>

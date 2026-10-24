<script setup>
/**
 * 点单收银台。
 *
 * 扫码枪按"键盘输入设备"处理：输入框常驻焦点、禁用输入法、
 * 以回车结束一次扫码，命中助记码/条码即加入购物车。
 */
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const router = useRouter()
const session = useSessionStore()
const toast = useToastStore()

const categories = ref([])
const dishes = ref([])
const activeCategory = ref(null)
const keyword = ref('')
const scanBuffer = ref('')
const scanInput = ref(null)
const cart = ref([])
const tableNo = ref('')
const busy = ref(false)

const visibleDishes = computed(() => {
  const kw = keyword.value.trim()
  let list = dishes.value
  if (activeCategory.value) list = list.filter((d) => d.category_id === activeCategory.value)
  if (!kw) return list
  return list.filter((d) => d.name.includes(kw) || (d.code || '').includes(kw))
})

const totalCent = computed(() => cart.value.reduce((s, i) => s + i.price_cent * i.qty, 0))
const totalYuan = computed(() => (totalCent.value / 100).toFixed(2))

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

function addDish(dish) {
  const row = cart.value.find((i) => i.dishId === dish.id)
  if (row) row.qty += 1
  else
    cart.value.push({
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
  if (row.qty <= 0) cart.value = cart.value.filter((i) => i !== row)
}

function clearCart() {
  cart.value = []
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

async function loadMenu() {
  const [catRes, dishRes] = await Promise.all([api.menu.categories(), api.menu.dishes({})])
  categories.value = catRes.rows
  dishes.value = dishRes.rows
  if (!activeCategory.value && categories.value.length) activeCategory.value = categories.value[0].id
}

async function checkout() {
  if (!cart.value.length) {
    toast.warn('购物车为空')
    return
  }
  if (!session.operator) {
    toast.warn('请先登录操作员')
    return
  }
  busy.value = true
  try {
    const res = await api.order.create({
      tableNo: tableNo.value,
      items: cart.value.map((i) => ({ dishId: i.dishId, qty: i.qty, remark: i.remark }))
    })
    toast.success(`已开单 ${res.order.order_no}，应收 ¥${yuan(res.order.total_cent)}`)
    cart.value = []
    tableNo.value = ''
    router.push({ name: 'pay', params: { orderId: res.order.id } })
  } catch (err) {
    toast.fromError(err, '开单失败：')
  } finally {
    busy.value = false
  }
}

/** 全局键盘：F2 聚焦扫码框（扫码枪通常自带回车，无需额外处理） */
function onKeydown(e) {
  if (e.key === 'F2') {
    e.preventDefault()
    scanInput.value?.focus()
  }
}

onMounted(async () => {
  await loadMenu()
  nextTick(() => scanInput.value?.focus())
  window.addEventListener('keydown', onKeydown)
})
onUnmounted(() => window.removeEventListener('keydown', onKeydown))
</script>

<template>
  <div class="cashier">
    <div class="left">
      <div class="panel scan-bar">
        <span class="muted">扫码(F2)</span>
        <input
          ref="scanInput"
          v-model="scanBuffer"
          class="grow ime-off"
          placeholder="用扫码枪扫描菜品条码 / 助记码后回车"
          @keyup.enter="onScanEnter"
        />
        <input v-model="keyword" class="search" placeholder="搜索菜名" />
      </div>

      <div class="cats">
        <button
          class="btn sm"
          :class="{ primary: activeCategory === null }"
          @click="activeCategory = null"
        >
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

    <div class="right panel">
      <div class="row">
        <div class="field grow">
          <label>桌号 / 牌号</label>
          <input v-model="tableNo" placeholder="如 A3" />
        </div>
        <button class="btn sm" @click="clearCart">清空</button>
      </div>

      <div class="cart">
        <table class="grid">
          <thead>
            <tr>
              <th>菜品</th>
              <th style="width: 92px">数量</th>
              <th style="width: 70px">小计</th>
              <th style="width: 30px"></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in cart" :key="row.dishId">
              <td>
                <div>{{ row.name }}</div>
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
              <td>
                <button class="btn sm danger" @click="changeQty(row, -row.qty)">×</button>
              </td>
            </tr>
            <tr v-if="!cart.length">
              <td colspan="4" class="muted" style="text-align: center; padding: 24px">
                点击左侧菜品或使用扫码枪添加
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <div class="foot">
        <div class="row">
          <span class="muted">共 {{ cart.length }} 项</span>
          <div class="grow"></div>
          <span class="muted">应收</span>
          <strong class="total">¥{{ totalYuan }}</strong>
        </div>
        <button class="btn primary block" :disabled="busy || !cart.length" @click="checkout">
          {{ busy ? '开单中…' : '开单并收款' }}
        </button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.cashier {
  display: grid;
  grid-template-columns: 1fr 420px;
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
  width: 160px;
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
  grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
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
.right {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  min-height: 0;
}
.cart {
  flex: 1;
  overflow: auto;
  min-height: 0;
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
</style>

<script setup>
/**
 * 菜单管理：分类与菜品增删改查，含厨房打印配置。
 * 价格在界面上按"元"输入，提交时换算为"分"。
 */
import { computed, onMounted, reactive, ref } from 'vue'
import api from '../api/index.js'
import { useToastStore } from '../stores/app.js'

const toast = useToastStore()

const categories = ref([])
const dishes = ref([])
const printers = ref([])
const activeCategory = ref(null)

const dishForm = reactive({
  id: null,
  category_id: null,
  name: '',
  code: '',
  priceYuan: '',
  unit: '份',
  print_kitchen: 1,
  kitchen_printer_id: null,
  is_enabled: 1,
  sort_no: 0,
  remark: ''
})
const categoryName = ref('')
const showDishForm = ref(false)

const kitchenPrinters = computed(() => printers.value.filter((p) => p.usage === 'kitchen'))

async function loadAll() {
  const [catRes, dishRes, printerRes] = await Promise.all([
    api.menu.categories(),
    api.menu.dishes({}),
    api.printer.list()
  ])
  categories.value = catRes.rows
  dishes.value = dishRes.rows
  printers.value = printerRes.rows
  if (!activeCategory.value && categories.value.length) activeCategory.value = categories.value[0].id
}

const visibleDishes = computed(() =>
  activeCategory.value ? dishes.value.filter((d) => d.category_id === activeCategory.value) : dishes.value
)

function yuan(cent) {
  return (Number(cent || 0) / 100).toFixed(2)
}

async function addCategory() {
  const name = categoryName.value.trim()
  if (!name) {
    toast.warn('请输入分类名称')
    return
  }
  try {
    await api.menu.saveCategory({ name, sort_no: (categories.value.length + 1) * 10 })
    categoryName.value = ''
    toast.success('分类已新增')
    await loadAll()
  } catch (err) {
    toast.fromError(err, '新增失败：')
  }
}

async function removeCategory(cat) {
  if (!confirm(`确定删除分类「${cat.name}」？`)) return
  try {
    await api.menu.removeCategory(cat.id)
    toast.success('分类已删除')
    if (activeCategory.value === cat.id) activeCategory.value = null
    await loadAll()
  } catch (err) {
    toast.fromError(err, '删除失败：')
  }
}

function openDishForm(dish = null) {
  if (dish) {
    Object.assign(dishForm, {
      id: dish.id,
      category_id: dish.category_id,
      name: dish.name,
      code: dish.code || '',
      priceYuan: yuan(dish.price_cent),
      unit: dish.unit || '份',
      print_kitchen: dish.print_kitchen ? 1 : 0,
      kitchen_printer_id: dish.kitchen_printer_id || null,
      is_enabled: dish.is_enabled ? 1 : 0,
      sort_no: dish.sort_no || 0,
      remark: dish.remark || ''
    })
  } else {
    Object.assign(dishForm, {
      id: null,
      category_id: activeCategory.value || categories.value[0]?.id || null,
      name: '',
      code: '',
      priceYuan: '',
      unit: '份',
      print_kitchen: 1,
      kitchen_printer_id: null,
      is_enabled: 1,
      sort_no: 0,
      remark: ''
    })
  }
  showDishForm.value = true
}

async function saveDish() {
  if (!dishForm.name.trim()) {
    toast.warn('请输入菜品名称')
    return
  }
  if (!dishForm.category_id) {
    toast.warn('请选择分类')
    return
  }
  const priceCent = Math.round(Number(dishForm.priceYuan) * 100)
  if (!Number.isFinite(priceCent) || priceCent < 0) {
    toast.warn('请输入正确的价格')
    return
  }
  try {
    await api.menu.saveDish({
      id: dishForm.id || undefined,
      category_id: dishForm.category_id,
      name: dishForm.name.trim(),
      code: dishForm.code.trim() || null,
      price_cent: priceCent,
      unit: dishForm.unit,
      print_kitchen: dishForm.print_kitchen,
      kitchen_printer_id: dishForm.kitchen_printer_id || null,
      is_enabled: dishForm.is_enabled,
      sort_no: Number(dishForm.sort_no) || 0,
      remark: dishForm.remark || null
    })
    toast.success(dishForm.id ? '菜品已更新' : '菜品已新增')
    showDishForm.value = false
    await loadAll()
  } catch (err) {
    toast.fromError(err, '保存失败：')
  }
}

async function removeDish(dish) {
  if (!confirm(`确定删除菜品「${dish.name}」？历史订单仍保留名称快照。`)) return
  try {
    await api.menu.removeDish(dish.id)
    toast.success('菜品已删除')
    await loadAll()
  } catch (err) {
    toast.fromError(err, '删除失败：')
  }
}

function printerName(id) {
  return printers.value.find((p) => p.id === id)?.name || ''
}

onMounted(loadAll)
</script>

<template>
  <div class="page">
    <div class="panel cats">
      <div class="row">
        <h3>分类</h3>
        <div class="grow"></div>
        <input v-model="categoryName" class="mini" placeholder="新分类名称" @keyup.enter="addCategory" />
        <button class="btn sm primary" @click="addCategory">新增</button>
      </div>
      <div class="cat-list">
        <div
          v-for="c in categories"
          :key="c.id"
          class="cat"
          :class="{ active: activeCategory === c.id }"
          @click="activeCategory = c.id"
        >
          <span>{{ c.name }}</span>
          <span class="muted small">{{ c.dish_count ?? 0 }}</span>
          <button class="btn sm danger" @click.stop="removeCategory(c)">×</button>
        </div>
      </div>
    </div>

    <div class="panel dishes">
      <div class="row">
        <h3>菜品（{{ visibleDishes.length }}）</h3>
        <div class="grow"></div>
        <button class="btn sm primary" @click="openDishForm()">新增菜品</button>
      </div>
      <table class="grid">
        <thead>
          <tr>
            <th>名称</th>
            <th style="width: 100px">助记码</th>
            <th style="width: 80px">价格</th>
            <th style="width: 60px">单位</th>
            <th style="width: 90px">厨房打印</th>
            <th style="width: 140px">指定打印机</th>
            <th style="width: 70px">状态</th>
            <th style="width: 110px"></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="d in visibleDishes" :key="d.id">
            <td>{{ d.name }}</td>
            <td class="mono small">{{ d.code || '—' }}</td>
            <td class="mono">¥{{ yuan(d.price_cent) }}</td>
            <td>{{ d.unit }}</td>
            <td>
              <span class="tag" :class="d.print_kitchen ? 'green' : ''">
                {{ d.print_kitchen ? '参与' : '不参与' }}
              </span>
            </td>
            <td class="small muted">{{ printerName(d.kitchen_printer_id) || '按分类兜底' }}</td>
            <td>
              <span class="tag" :class="d.is_enabled ? 'blue' : ''">{{ d.is_enabled ? '在售' : '停售' }}</span>
            </td>
            <td>
              <button class="btn sm" @click="openDishForm(d)">编辑</button>
              <button class="btn sm danger" @click="removeDish(d)">删除</button>
            </td>
          </tr>
          <tr v-if="!visibleDishes.length">
            <td colspan="8" class="muted" style="text-align: center; padding: 30px">该分类下暂无菜品</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div v-if="showDishForm" class="modal">
      <div class="panel modal-body">
        <div class="row">
          <h3>{{ dishForm.id ? '编辑菜品' : '新增菜品' }}</h3>
          <div class="grow"></div>
          <button class="btn sm" @click="showDishForm = false">关闭</button>
        </div>

        <div class="form-grid">
          <div class="field">
            <label>菜品名称 *</label>
            <input v-model="dishForm.name" />
          </div>
          <div class="field">
            <label>所属分类 *</label>
            <select v-model.number="dishForm.category_id">
              <option v-for="c in categories" :key="c.id" :value="c.id">{{ c.name }}</option>
            </select>
          </div>
          <div class="field">
            <label>价格（元）*</label>
            <input v-model="dishForm.priceYuan" placeholder="如 38.00" />
          </div>
          <div class="field">
            <label>助记码 / 条码</label>
            <input v-model="dishForm.code" placeholder="如 xcr / 6901234" />
          </div>
          <div class="field">
            <label>单位</label>
            <input v-model="dishForm.unit" />
          </div>
          <div class="field">
            <label>排序</label>
            <input v-model.number="dishForm.sort_no" type="number" />
          </div>
          <div class="field">
            <label>参与厨房打印</label>
            <select v-model.number="dishForm.print_kitchen">
              <option :value="1">参与</option>
              <option :value="0">不参与（如酒水、预包装）</option>
            </select>
          </div>
          <div class="field">
            <label>指定厨房打印机</label>
            <select v-model.number="dishForm.kitchen_printer_id">
              <option :value="null">按分类兜底</option>
              <option v-for="p in kitchenPrinters" :key="p.id" :value="p.id">{{ p.name }}</option>
            </select>
          </div>
          <div class="field">
            <label>状态</label>
            <select v-model.number="dishForm.is_enabled">
              <option :value="1">在售</option>
              <option :value="0">停售</option>
            </select>
          </div>
          <div class="field span2">
            <label>备注</label>
            <input v-model="dishForm.remark" />
          </div>
        </div>

        <div class="row" style="justify-content: flex-end">
          <button class="btn" @click="showDishForm = false">取消</button>
          <button class="btn primary" @click="saveDish">保存</button>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.page {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.panel {
  padding: 14px;
}
h3 {
  margin: 0;
  font-size: 15px;
}
.cat-list {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 10px;
}
.cat {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 6px 10px;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  cursor: pointer;
  background: #fff;
}
.cat.active {
  border-color: var(--c-primary);
  background: var(--c-primary-dim);
}
.mini {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 6px 10px;
  width: 160px;
}
.modal {
  position: fixed;
  inset: 0;
  background: rgba(16, 24, 40, 0.35);
  display: grid;
  place-items: center;
  z-index: 50;
}
.modal-body {
  width: min(680px, 92vw);
  max-height: 88vh;
  overflow: auto;
  padding: 18px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.form-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 12px;
}
.span2 {
  grid-column: span 2;
}
.field input,
.field select {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.small {
  font-size: 12px;
}
</style>

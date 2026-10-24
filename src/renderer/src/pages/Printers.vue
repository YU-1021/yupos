<script setup>
/**
 * 打印机设置：绑定 Windows 打印机、测试页、分类兜底映射、钱箱。
 */
import { computed, onMounted, reactive, ref } from 'vue'
import api from '../api/index.js'
import { useToastStore } from '../stores/app.js'

const toast = useToastStore()

const configured = ref([])
const systemPrinters = ref([])
const categories = ref([])
const categoryMap = ref([])
const busy = ref(false)

const form = reactive({
  id: null,
  name: '',
  usage: 'kitchen',
  paper_cols: 32,
  cut_mode: 0,
  is_default: 0,
  is_enabled: 1,
  remark: ''
})

const mapSelection = reactive({})

const kitchenPrinters = computed(() => configured.value.filter((p) => p.usage === 'kitchen'))
const receiptPrinters = computed(() => configured.value.filter((p) => p.usage === 'receipt'))

async function loadAll() {
  const [c, sys, cats, map] = await Promise.all([
    api.printer.list(),
    api.printer.systemList().catch(() => []),
    api.menu.categories(),
    api.printer.categoryMap()
  ])
  configured.value = c.rows
  systemPrinters.value = Array.isArray(sys) ? sys : []
  categories.value = cats.rows
  categoryMap.value = map.rows
  for (const cat of categories.value) {
    mapSelection[cat.id] = categoryMap.value.filter((m) => m.category_id === cat.id).map((m) => m.printer_id)
  }
}

function resetForm() {
  Object.assign(form, {
    id: null,
    name: '',
    usage: 'kitchen',
    paper_cols: 32,
    cut_mode: 0,
    is_default: 0,
    is_enabled: 1,
    remark: ''
  })
}

function edit(row) {
  Object.assign(form, {
    id: row.id,
    name: row.name,
    usage: row.usage,
    paper_cols: row.paper_cols,
    cut_mode: row.cut_mode,
    is_default: row.is_default,
    is_enabled: row.is_enabled,
    remark: row.remark || ''
  })
}

async function save() {
  if (!form.name.trim()) {
    toast.warn('请选择或填写打印机名称')
    return
  }
  busy.value = true
  try {
    await api.printer.save({ ...form })
    toast.success('打印机已保存')
    resetForm()
    await loadAll()
  } catch (err) {
    toast.fromError(err, '保存失败：')
  } finally {
    busy.value = false
  }
}

async function remove(row) {
  if (!confirm(`确定删除打印机「${row.name}」？`)) return
  try {
    await api.printer.remove(row.id)
    toast.success('已删除')
    await loadAll()
  } catch (err) {
    toast.fromError(err, '删除失败：')
  }
}

async function test(row) {
  busy.value = true
  try {
    await api.printer.test({ printerName: row.name, paperCols: row.paper_cols })
    toast.success(`测试页已发送到「${row.name}」，请检查纸张内容`)
  } catch (err) {
    toast.fromError(err, '打印失败：')
  } finally {
    busy.value = false
  }
}

async function openDrawer(row) {
  try {
    await api.printer.openCashDrawer({ printerName: row.name })
    toast.success('钱箱指令已发送')
  } catch (err) {
    toast.fromError(err, '钱箱打开失败：')
  }
}

async function saveCategoryMap() {
  try {
    for (const cat of categories.value) {
      await api.printer.saveCategoryMap(cat.id, mapSelection[cat.id] || [])
    }
    toast.success('分类打印映射已保存')
    await loadAll()
  } catch (err) {
    toast.fromError(err, '保存失败：')
  }
}

function useSystemPrinter(p) {
  form.name = p.name
}

onMounted(loadAll)
</script>

<template>
  <div class="page">
    <div class="panel">
      <div class="row">
        <h3>本机已配置打印机</h3>
        <div class="grow"></div>
        <button class="btn sm" :disabled="busy" @click="loadAll">刷新</button>
      </div>
      <table class="grid">
        <thead>
          <tr>
            <th>名称</th>
            <th style="width: 90px">用途</th>
            <th style="width: 70px">列数</th>
            <th style="width: 80px">默认</th>
            <th style="width: 70px">状态</th>
            <th style="width: 220px"></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in configured" :key="p.id">
            <td>{{ p.name }}</td>
            <td>
              <span class="tag" :class="p.usage === 'receipt' ? 'blue' : 'green'">
                {{ p.usage === 'receipt' ? '前台小票' : '厨房单' }}
              </span>
            </td>
            <td>{{ p.paper_cols }}</td>
            <td>{{ p.is_default ? '是' : '—' }}</td>
            <td><span class="tag" :class="p.is_enabled ? 'blue' : 'red'">{{ p.is_enabled ? '启用' : '停用' }}</span></td>
            <td>
              <button class="btn sm" @click="test(p)">测试打印</button>
              <button class="btn sm" @click="openDrawer(p)">开钱箱</button>
              <button class="btn sm" @click="edit(p)">编辑</button>
              <button class="btn sm danger" @click="remove(p)">删除</button>
            </td>
          </tr>
          <tr v-if="!configured.length">
            <td colspan="6" class="muted" style="text-align: center; padding: 24px">
              尚未配置打印机。请从下方系统打印机列表中选择。
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="cols">
      <div class="panel">
        <h3>系统打印机（Windows）</h3>
        <p class="muted small">点击名称可填入右侧表单。若列表为空，请确认 Print Spooler 服务已启动。</p>
        <div class="sys-list">
          <button v-for="p in systemPrinters" :key="p.name" class="sys" @click="useSystemPrinter(p)">
            <b>{{ p.name }}</b>
            <span class="muted small">
              {{ p.port }} · {{ p.driver }}
              <span v-if="p.isDefault"> · 默认</span>
              <span v-if="p.workOffline"> · 离线</span>
            </span>
          </button>
          <div v-if="!systemPrinters.length" class="muted small">未读取到系统打印机</div>
        </div>
      </div>

      <div class="panel">
        <h3>{{ form.id ? '编辑打印机' : '新增打印机' }}</h3>
        <div class="form">
          <div class="field">
            <label>打印机名称 *</label>
            <input v-model="form.name" placeholder="与 Windows 打印机名称完全一致" />
          </div>
          <div class="field">
            <label>用途</label>
            <select v-model="form.usage">
              <option value="receipt">前台小票</option>
              <option value="kitchen">厨房单</option>
            </select>
          </div>
          <div class="field">
            <label>纸张列数</label>
            <select v-model.number="form.paper_cols">
              <option :value="32">58mm（32 列）</option>
              <option :value="48">80mm（48 列）</option>
            </select>
          </div>
          <div class="field">
            <label>切纸方式</label>
            <select v-model.number="form.cut_mode">
              <option :value="0">全切</option>
              <option :value="1">半切</option>
            </select>
          </div>
          <div class="field">
            <label>设为该用途默认</label>
            <select v-model.number="form.is_default">
              <option :value="1">是</option>
              <option :value="0">否</option>
            </select>
          </div>
          <div class="field">
            <label>启用</label>
            <select v-model.number="form.is_enabled">
              <option :value="1">启用</option>
              <option :value="0">停用</option>
            </select>
          </div>
          <div class="field">
            <label>备注</label>
            <input v-model="form.remark" />
          </div>
          <div class="row" style="justify-content: flex-end">
            <button class="btn" @click="resetForm">重置</button>
            <button class="btn primary" :disabled="busy" @click="save">保存</button>
          </div>
        </div>
      </div>
    </div>

    <div class="panel">
      <div class="row">
        <h3>分类 → 厨房打印机 兜底映射</h3>
        <span class="muted small">菜品未指定打印机时生效；一个分类可映射多台实现分单多打。</span>
        <div class="grow"></div>
        <button class="btn sm primary" @click="saveCategoryMap">保存映射</button>
      </div>
      <table class="grid">
        <thead>
          <tr>
            <th style="width: 200px">分类</th>
            <th>厨房打印机（可多选）</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="c in categories" :key="c.id">
            <td>{{ c.name }}</td>
            <td>
              <label v-for="p in kitchenPrinters" :key="p.id" class="chk">
                <input v-model="mapSelection[c.id]" type="checkbox" :value="p.id" />
                {{ p.name }}
              </label>
              <span v-if="!kitchenPrinters.length" class="muted small">尚未配置厨房打印机</span>
            </td>
          </tr>
        </tbody>
      </table>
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
  margin: 0 0 8px;
  font-size: 15px;
}
.cols {
  display: grid;
  grid-template-columns: 1fr 380px;
  gap: 12px;
  align-items: start;
}
.sys-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  max-height: 340px;
  overflow: auto;
}
.sys {
  text-align: left;
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  background: #fff;
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.sys:hover {
  border-color: var(--c-primary);
}
.form {
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.field input,
.field select {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.chk {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  margin-right: 14px;
}
.small {
  font-size: 12px;
}
</style>

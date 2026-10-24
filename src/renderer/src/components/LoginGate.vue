<script setup>
/**
 * 登录门：收银员开工前先选定身份。
 * 默认操作员口令为 1234（首次运行由主进程创建）。
 */
import { computed, onMounted, ref } from 'vue'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const session = useSessionStore()
const toast = useToastStore()

const operators = ref([])
const selectedId = ref(null)
const password = ref('')
const busy = ref(false)
const error = ref('')

const selected = computed(() => operators.value.find((o) => o.id === selectedId.value) || null)

onMounted(async () => {
  try {
    operators.value = await api.session.list()
    const remembered = Number(localStorage.getItem('yupos.operatorId'))
    if (remembered && operators.value.some((o) => o.id === remembered)) selectedId.value = remembered
    else if (operators.value.length) selectedId.value = operators.value[0].id
  } catch (err) {
    error.value = err.message
  }
})

async function submit() {
  error.value = ''
  if (!selectedId.value) {
    error.value = '请选择操作员'
    return
  }
  busy.value = true
  try {
    const operator = await api.session.login(selected.value.name, password.value)
    session.setOperator(operator.operator || operator)
    localStorage.setItem('yupos.operatorId', String(session.operator.id))
    toast.success(`欢迎，${session.operator.name}`)
  } catch (err) {
    error.value = err.message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="gate">
    <div class="panel card">
      <h2>收银员登录</h2>
      <p class="muted">所有收款、作废操作都会记录到所选操作员名下。</p>

      <div class="field">
        <label>操作员</label>
        <select v-model.number="selectedId">
          <option v-for="o in operators" :key="o.id" :value="o.id">
            {{ o.name }}（{{ o.role === 'manager' ? '店长' : '收银员' }}{{ o.has_password ? '' : '，未设口令' }}）
          </option>
        </select>
      </div>

      <div class="field">
        <label>口令</label>
        <input v-model="password" type="password" placeholder="默认 1234" @keyup.enter="submit" />
      </div>

      <p v-if="error" class="err">{{ error }}</p>

      <button class="btn primary block" :disabled="busy" @click="submit">
        {{ busy ? '登录中…' : '登录' }}
      </button>

      <p v-if="!operators.length" class="muted small">
        未读取到操作员，请到「系统设置 → 操作员」新增。
      </p>
    </div>
  </div>
</template>

<style scoped>
.gate {
  display: grid;
  place-items: center;
  height: 100%;
}
.card {
  width: 360px;
  padding: 24px;
  display: flex;
  flex-direction: column;
  gap: 12px;
}
h2 {
  margin: 0;
}
.block {
  width: 100%;
  padding: 10px;
}
.err {
  color: var(--c-danger);
  margin: 0;
  font-size: 13px;
}
.small {
  font-size: 12px;
  margin: 0;
}
</style>

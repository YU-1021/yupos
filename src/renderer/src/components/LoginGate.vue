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

/**
 * 仍在用默认口令的提醒。
 * 首次运行会创建"收银员/1234"，店里不改正等于谁都能开钱箱、作废订单。
 * 作用域是全局的（只要有未改口令且从未登录过的在用操作员就提示），
 * 因此不能只在选中该操作员时才提醒。
 */
const defaultPwdHint = computed(() =>
  operators.value.some((o) => o.is_enabled && o.has_password && !o.last_login_at)
)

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

      <p v-if="defaultPwdHint" class="warn">
        仍有操作员使用初始口令 <strong>1234</strong>，建议登录后到「系统设置 → 操作员」立即修改
      </p>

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
  padding: var(--sp-6);
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
}
h2 {
  margin: 0;
}
.block {
  width: 100%;
  padding: var(--sp-3);
}
.err {
  color: var(--c-danger);
  margin: 0;
  font-size: 13px;
}
/* .small 用全局样式 */
.warn {
  background: var(--c-warn-dim);
  color: var(--c-warn);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-3);
  font-size: 12px;
  line-height: 1.6;
  margin: 0;
}
</style>

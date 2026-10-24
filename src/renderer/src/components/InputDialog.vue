<script setup>
/**
 * 应用内输入弹窗。
 *
 * 为什么不用 window.prompt：**Electron 渲染进程不支持它**，
 * 调用会抛 "prompt() is not supported." —— 表现为"按钮点了没反应"，
 * 这是本项目踩过的真实坑（退菜份数、作废原因都因此静默失败）。
 * 因此所有需要收银员输入的地方一律用本组件。
 *
 * 用法：
 *   <InputDialog v-model="show" title="退菜份数" type="number"
 *                :chips="[1,2,3]" @confirm="onConfirm" />
 */
import { nextTick, ref, watch } from 'vue'

const props = defineProps({
  modelValue: { type: Boolean, default: false },
  title: { type: String, default: '请输入' },
  label: { type: String, default: '' },
  /** text | number */
  type: { type: String, default: 'text' },
  placeholder: { type: String, default: '' },
  defaultValue: { type: [String, Number], default: '' },
  /** 快捷选项（如退菜份数 1/2/3） */
  chips: { type: Array, default: () => [] },
  confirmText: { type: String, default: '确定' },
  /** 是否必填（空值不允许提交） */
  required: { type: Boolean, default: true },
  hint: { type: String, default: '' }
})

const emit = defineEmits(['update:modelValue', 'confirm', 'cancel'])

const value = ref('')
const error = ref('')
const inputRef = ref(null)

watch(
  () => props.modelValue,
  (open) => {
    if (!open) return
    value.value = props.defaultValue === undefined || props.defaultValue === null ? '' : String(props.defaultValue)
    error.value = ''
    nextTick(() => {
      inputRef.value?.focus()
      inputRef.value?.select?.()
    })
  },
  { immediate: true }
)

function close() {
  emit('update:modelValue', false)
}

function pick(chip) {
  value.value = String(chip)
  error.value = ''
}

function submit() {
  const v = String(value.value ?? '').trim()
  if (props.required && !v) {
    error.value = '请填写后再确定'
    return
  }
  if (props.type === 'number') {
    const n = Number(v)
    if (!Number.isFinite(n)) {
      error.value = '请输入数字'
      return
    }
    emit('confirm', n)
  } else {
    emit('confirm', v)
  }
  close()
}

function cancel() {
  emit('cancel')
  close()
}
</script>

<template>
  <div v-if="modelValue" class="dlg-mask" @click.self="cancel">
    <div class="dlg panel" @keydown.esc="cancel">
      <h3>{{ title }}</h3>
      <div v-if="label" class="muted small">{{ label }}</div>

      <div v-if="chips.length" class="chips">
        <button v-for="c in chips" :key="String(c)" class="btn sm" :class="{ primary: String(c) === String(value) }" @click="pick(c)">
          {{ c }}
        </button>
      </div>

      <input
        ref="inputRef"
        v-model="value"
        class="dlg-input ime-off"
        :type="type"
        :placeholder="placeholder"
        @keyup.enter="submit"
      />
      <div v-if="error" class="err">{{ error }}</div>
      <div v-if="hint" class="muted tiny">{{ hint }}</div>

      <div class="row foot">
        <button class="btn" @click="cancel">取消</button>
        <button class="btn primary" @click="submit">{{ confirmText }}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.dlg-mask {
  position: fixed;
  inset: 0;
  background: rgba(16, 24, 40, 0.35);
  display: grid;
  place-items: center;
  z-index: 200;
}
.dlg {
  width: min(380px, 92vw);
  padding: var(--sp-5);
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
}
/* h3 用全局样式 */
.dlg-input {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: var(--sp-2) var(--sp-3);
  font-size: 16px;
  outline: none;
}
.dlg-input:focus {
  border-color: var(--c-primary);
}
.chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--sp-2);
}
.chips button {
  min-width: 40px;
}
.foot {
  justify-content: flex-end;
}
.err {
  color: var(--c-danger);
  font-size: 13px;
}
/* .small 用全局样式 */
.tiny {
  font-size: 11px;
  line-height: 1.5;
}
</style>

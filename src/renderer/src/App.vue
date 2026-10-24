<script setup>
/**
 * 应用外壳：左侧导航 + 顶部状态条 + 全局提示 + 登录门。
 * 未登录操作员时阻断业务界面：收银/退款等操作必须落到人，才能满足审计要求。
 */
import { computed, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { navRoutes } from './router/index.js'
import { useSessionStore, useToastStore } from './stores/app.js'
import LoginGate from './components/LoginGate.vue'

const session = useSessionStore()
const toast = useToastStore()
const route = useRoute()
const router = useRouter()

const currentTitle = computed(() => route.meta?.title || '')
const needsLogin = computed(() => session.ready && !session.operator)

onMounted(async () => {
  try {
    await session.bootstrap()
    await session.refreshHealth()
  } catch (err) {
    toast.fromError(err, '初始化失败：')
  }
  api_onNotice()
})

function api_onNotice() {
  // 主进程提示（如"首次运行已创建默认操作员"）直接转成界面提示
  try {
    window.yupos?.on?.notice?.((payload) => {
      const level = payload?.level || 'info'
      toast.push(payload?.message || '', level === 'warn' ? 'warn' : level === 'error' ? 'error' : 'info')
    })
  } catch {
    /* 忽略 */
  }
}

function go(name) {
  router.push({ name })
}
</script>

<template>
  <div class="shell">
    <aside class="side">
      <div class="brand">
        <span class="logo">玉</span>
        <div>
          <div class="brand-name">{{ session.shopName }}</div>
          <div class="brand-sub">收银系统 v{{ session.version }}</div>
        </div>
      </div>
      <nav>
        <button
          v-for="r in navRoutes"
          :key="r.name"
          class="nav-item"
          :class="{ active: route.name === r.name }"
          @click="go(r.name)"
        >
          <span class="nav-icon">{{ r.meta.icon }}</span>
          <span>{{ r.meta.title }}</span>
        </button>
      </nav>
      <div class="side-foot">
        <!-- 运行模式常驻可见：收银员必须一眼知道现在是不是"动真格" -->
        <div class="row">
          <span class="dot" :class="session.isDevMode ? 'dev' : 'ok'"></span>
          <span class="muted">{{ session.appModeText }}</span>
          <div class="grow"></div>
          <span class="muted tiny" :title="session.modeHint">
            {{ session.isDevMode ? '模拟' : '真实' }}
          </span>
        </div>
      </div>
    </aside>

    <main class="main">
      <header class="topbar panel">
        <div class="row">
          <strong>{{ currentTitle }}</strong>
          <span class="muted">机器号 {{ session.appInfo?.machineNo || '-' }}</span>
        </div>
        <div class="row grow" style="justify-content: flex-end">
          <span
            class="tag"
            :class="session.isDevMode ? 'orange' : 'green'"
            :title="session.modeHint"
          >
            {{ session.isDevMode ? '模拟模式' : '生产模式' }}
          </span>
          <span class="muted">操作员：</span>
          <strong>{{ session.operatorName }}</strong>
          <button v-if="session.operator" class="btn sm" @click="session.logout()">切换</button>
        </div>
      </header>

      <section class="content">
        <router-view v-if="!needsLogin" />
        <LoginGate v-else />
      </section>
    </main>

    <div class="toasts">
      <div v-for="t in toast.items" :key="t.id" class="toast" :class="t.type" @click="toast.dismiss(t.id)">
        {{ t.message }}
      </div>
    </div>
  </div>
</template>

<style scoped>
.shell {
  display: flex;
  height: 100%;
}
.side {
  width: 190px;
  background: var(--c-side-bg);
  color: var(--c-side-text);
  display: flex;
  flex-direction: column;
  flex-shrink: 0;
}
.brand {
  display: flex;
  gap: 10px;
  align-items: center;
  padding: 16px 14px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
}
.logo {
  width: 32px;
  height: 32px;
  border-radius: 8px;
  background: var(--c-primary);
  color: #fff;
  display: grid;
  place-items: center;
  font-weight: 700;
}
.brand-name {
  color: #fff;
  font-weight: 600;
}
.brand-sub {
  font-size: 12px;
  opacity: 0.6;
}
nav {
  padding: 8px;
  display: flex;
  flex-direction: column;
  gap: 2px;
  flex: 1;
}
.nav-item {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 10px 12px;
  border: none;
  background: transparent;
  color: var(--c-side-text);
  border-radius: var(--radius);
  text-align: left;
}
.nav-item:hover {
  background: rgba(255, 255, 255, 0.06);
  color: #fff;
}
.nav-item.active {
  background: var(--c-primary);
  color: #fff;
}
.nav-icon {
  width: 18px;
  text-align: center;
  opacity: 0.9;
}
.side-foot {
  padding: 12px 14px;
  border-top: 1px solid rgba(255, 255, 255, 0.08);
  font-size: 12px;
}
.dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: #6b7684;
  display: inline-block;
}
.dot.ok {
  background: #22c55e;
}
/* 模拟模式用橙色警示：与生产模式必须一眼可分 */
.dot.dev {
  background: #f59e0b;
}
.tiny {
  font-size: 11px;
}
.main {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  padding: 12px;
  gap: 12px;
}
.topbar {
  padding: 10px 14px;
  display: flex;
  align-items: center;
}
.content {
  flex: 1;
  min-height: 0;
  overflow: auto;
}
.toasts {
  position: fixed;
  right: 18px;
  bottom: 18px;
  display: flex;
  flex-direction: column;
  gap: 8px;
  z-index: 999;
  max-width: 380px;
}
.toast {
  padding: 10px 14px;
  border-radius: var(--radius);
  background: #333c4a;
  color: #fff;
  box-shadow: 0 6px 18px rgba(16, 24, 40, 0.18);
  cursor: pointer;
  font-size: 13px;
}
.toast.success {
  background: var(--c-success);
}
.toast.warn {
  background: var(--c-warn);
}
.toast.error {
  background: var(--c-danger);
}
</style>

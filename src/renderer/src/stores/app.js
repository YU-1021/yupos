/**
 * 全局状态：会话（当前操作员）、应用信息、轻量提示。
 */

import { defineStore } from 'pinia'
import api from '../api/index.js'

export const useSessionStore = defineStore('session', {
  state: () => ({
    operator: null,
    appInfo: null,
    health: null,
    loading: false,
    ready: false
  }),
  getters: {
    operatorName: (s) => s.operator?.name || '未登录',
    shopName: (s) => s.appInfo?.shopName || '大排档',
    payMock: (s) => !!s.appInfo?.pay?.mock,
    payReady: (s) => !!s.appInfo?.pay?.ready,
    payProblems: (s) => s.appInfo?.pay?.problems || [],
    version: (s) => s.appInfo?.version || '-',
    /** 运行模式：'prod' 生产 / 'dev' 模拟。读不到时按生产显示（安全默认） */
    appMode: (s) => s.appInfo?.mode?.mode || 'prod',
    appModeText: (s) => s.appInfo?.mode?.modeText || '生产模式',
    isDevMode: (s) => s.appInfo?.mode?.mode === 'dev',
    /** 顶部状态栏用的一句话 */
    modeHint: (s) =>
      s.appInfo?.mode?.mode === 'dev'
        ? '模拟模式：不真扣款、不送打印机'
        : '生产模式：真实扣款、真实打印'
  },
  actions: {
    async bootstrap() {
      this.loading = true
      try {
        const [session, appInfo] = await Promise.all([api.session.get(), api.appInfo()])
        this.operator = session?.operator || null
        this.appInfo = appInfo
        this.ready = true
      } finally {
        this.loading = false
      }
    },
    /** 切换运行模式后刷新，让顶部状态栏与各页面的可用性提示同步 */
    async refreshAppInfo() {
      this.appInfo = await api.appInfo()
      return this.appInfo
    },
    async refreshHealth() {
      this.health = await api.health()
      return this.health
    },
    async login(name, password) {
      const res = await api.session.login(name, password)
      this.operator = res.operator
      return res.operator
    },
    async logout() {
      await api.session.setOperator(null)
      this.operator = null
    },
    setOperator(operator) {
      this.operator = operator
    }
  }
})

export const useToastStore = defineStore('toast', {
  state: () => ({ items: [] }),
  actions: {
    push(message, type = 'info', timeout = 3200) {
      const id = Date.now() + Math.random()
      this.items.push({ id, message, type })
      setTimeout(() => this.dismiss(id), timeout)
      return id
    },
    info(msg) {
      return this.push(msg, 'info')
    },
    success(msg) {
      return this.push(msg, 'success')
    },
    warn(msg) {
      return this.push(msg, 'warn')
    },
    error(msg) {
      return this.push(msg, 'error', 6000)
    },
    /** 统一处理 ApiError */
    fromError(err, prefix = '') {
      return this.push(`${prefix}${err?.message || '操作失败'}`, 'error', 6000)
    },
    dismiss(id) {
      this.items = this.items.filter((t) => t.id !== id)
    }
  }
})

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
    version: (s) => s.appInfo?.version || '-'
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

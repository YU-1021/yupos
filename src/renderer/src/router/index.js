import { createRouter, createWebHashHistory } from 'vue-router'

/** 使用 hash 模式：打包后以 file:// 加载页面时最稳妥 */
const routes = [
  { path: '/', redirect: '/dashboard' },
  {
    path: '/dashboard',
    name: 'dashboard',
    component: () => import('../pages/Dashboard.vue'),
    meta: { title: '自检面板', icon: '◎' }
  },
  {
    path: '/cashier',
    name: 'cashier',
    component: () => import('../pages/Cashier.vue'),
    meta: { title: '点单收银', icon: '¥' }
  },
  {
    path: '/pay/:orderId',
    name: 'pay',
    component: () => import('../pages/PayPage.vue'),
    meta: { title: '收款', hidden: true }
  },
  {
    path: '/orders',
    name: 'orders',
    component: () => import('../pages/Orders.vue'),
    meta: { title: '订单管理', icon: '≡' }
  },
  {
    path: '/menu',
    name: 'menu',
    component: () => import('../pages/MenuAdmin.vue'),
    meta: { title: '菜单管理', icon: '☰' }
  },
  {
    path: '/printers',
    name: 'printers',
    component: () => import('../pages/Printers.vue'),
    meta: { title: '打印机设置', icon: '⎙' }
  },
  {
    path: '/settings',
    name: 'settings',
    component: () => import('../pages/Settings.vue'),
    meta: { title: '系统设置', icon: '⚙' }
  }
]

export const navRoutes = routes.filter((r) => r.meta?.title && !r.meta?.hidden)

const router = createRouter({
  history: createWebHashHistory(),
  routes
})

router.afterEach((to) => {
  document.title = to.meta?.title ? `${to.meta.title} - 大排档收银` : '大排档收银'
})

export default router

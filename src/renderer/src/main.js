/**
 * 渲染进程启动入口。
 */

import { createApp } from 'vue'
import { createPinia } from 'pinia'
import App from './App.vue'
import router from './router/index.js'
import './style.css'

const app = createApp(App)
app.use(createPinia())
app.use(router)

// 兜底：未捕获的前端异常打到控制台，便于开发期定位
app.config.errorHandler = (err, _instance, info) => {
  console.error('[renderer] 未捕获异常:', info, err)
}

app.mount('#app')

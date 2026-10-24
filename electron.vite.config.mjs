import { resolve } from 'node:path'
import { readFileSync } from 'node:fs'
import { defineConfig, externalizeDepsPlugin } from 'electron-vite'
import vue from '@vitejs/plugin-vue'

// 版本号唯一来源：package.json。
// 构建期注入，避免主进程/预加载/界面各写一个版本号而互相走样。
const pkg = JSON.parse(readFileSync(resolve(__dirname, 'package.json'), 'utf8'))
const APP_VERSION = JSON.stringify(pkg.version || '0.0.0')

export default defineConfig({
  main: {
    plugins: [externalizeDepsPlugin()],
    define: { __APP_VERSION__: APP_VERSION },
    resolve: {
      alias: { '@shared': resolve(__dirname, 'shared') }
    },
    build: {
      outDir: 'out/main',
      rollupOptions: {
        input: { index: resolve(__dirname, 'src/main/index.js') }
      }
    }
  },
  preload: {
    plugins: [externalizeDepsPlugin()],
    resolve: {
      alias: { '@shared': resolve(__dirname, 'shared') }
    },
    build: {
      outDir: 'out/preload',
      // preload 固定产出 CommonJS：Electron 对 ESM preload 的支持随版本变化，
      // CJS 在 contextBridge + contextIsolation 场景下最稳定。
      rollupOptions: {
        input: { index: resolve(__dirname, 'src/preload/index.js') },
        output: { format: 'cjs', entryFileNames: 'index.cjs' }
      }
    }
  },
  renderer: {
    root: resolve(__dirname, 'src/renderer'),
    resolve: {
      alias: {
        '@': resolve(__dirname, 'src/renderer/src'),
        '@shared': resolve(__dirname, 'shared')
      }
    },
    plugins: [vue()],
    build: {
      outDir: 'out/renderer',
      rollupOptions: {
        input: { index: resolve(__dirname, 'src/renderer/index.html') }
      }
    }
  }
})

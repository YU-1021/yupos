<script setup>
/**
 * 自检面板：一眼看清"数据库/迁移/支付配置/资料条数"是否就绪。
 * 这是框架阶段的主要验收界面。
 */
import { computed, onMounted, ref } from 'vue'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const session = useSessionStore()
const toast = useToastStore()

const health = ref(null)
const summary = ref(null)
const busy = ref(false)
const lastCheck = ref('')

const db = computed(() => health.value?.database || {})
const data = computed(() => health.value?.data || {})
const runtime = computed(() => health.value?.runtime || {})
const problems = computed(() => health.value?.problems || [])

const stats = computed(() => [
  { label: '菜品分类', value: data.value.categories },
  { label: '菜品', value: data.value.dishes },
  { label: '打印机', value: data.value.printers },
  { label: '操作员', value: data.value.operators },
  { label: '订单总数', value: data.value.orders },
  { label: '待支付', value: data.value.pendingOrders }
])

async function refresh() {
  busy.value = true
  try {
    health.value = await api.health()
    summary.value = await api.order.dailySummary()
    lastCheck.value = new Date().toLocaleTimeString('zh-CN')
  } catch (err) {
    toast.fromError(err, '自检失败：')
  } finally {
    busy.value = false
  }
}

/** 一键导出诊断信息：出问题时把这个文件发给技术支持 */
async function exportDiagnostics() {
  busy.value = true
  try {
    const res = await api.exportDiagnostics()
    toast.success('诊断信息已导出')
    await api.printer.revealPath(res.file)
  } catch (err) {
    toast.fromError(err, '导出失败：')
  } finally {
    busy.value = false
  }
}

/** 一键备份数据库（含 WAL，三个文件一起拷） */
async function backupDatabase() {
  const ok = confirm(
    '备份会把数据库文件复制到桌面。\n\n建议停止营业、退出程序后执行，避免备份到不完整的快照。\n\n现在执行吗？'
  )
  if (!ok) return
  busy.value = true
  try {
    const res = await api.backupDatabase()
    toast.success(`已备份 ${res.files.length} 个文件`)
    await api.printer.revealPath(`${res.folder}\\备份说明.txt`)
  } catch (err) {
    toast.fromError(err, '备份失败：')
  } finally {
    busy.value = false
  }
}

onMounted(refresh)
</script>

<template>
  <div class="page">
    <div class="panel block">
      <div class="row">
        <h3>运行自检</h3>
        <span v-if="lastCheck" class="muted">上次检查 {{ lastCheck }}</span>
        <div class="grow"></div>
        <button class="btn sm" :disabled="busy" @click="refresh">{{ busy ? '检查中…' : '重新检查' }}</button>
      </div>

      <div class="kv-grid">
        <div class="kv">
          <span class="muted">运行模式</span>
          <strong>{{ session.appInfo?.dev ? '开发' : '生产' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">SQLite 驱动</span>
          <strong>{{ db.driver || '-' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">SQLite 版本</span>
          <strong>{{ db.version || '-' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">WAL 模式</span>
          <strong>{{ db.journal || '-' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">外键约束</span>
          <strong>{{ db.foreignKeys ? '已开启' : '未开启' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">数据库版本</span>
          <strong>v{{ health?.migrations?.current ?? '-' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">本机 IP</span>
          <strong class="mono">{{ session.appInfo?.net?.localIPv4 }}</strong>
        </div>
        <div class="kv">
          <span class="muted">Node / Electron</span>
          <strong class="mono">
            {{ session.appInfo?.platform?.node }} / {{ session.appInfo?.platform?.electron || '-' }}
          </strong>
        </div>
        <div class="kv">
          <span class="muted">磁盘剩余</span>
          <strong :class="{ danger: runtime.diskFreeMB != null && runtime.diskFreeMB < 200 }">
            {{ runtime.diskFreeMB != null ? `${runtime.diskFreeMB} MB` : '-' }}
          </strong>
        </div>
        <div class="kv">
          <span class="muted">打印机</span>
          <strong>
            {{ runtime.printersConfigured ?? 0 }} 台
            <span v-if="runtime.printSimulate" class="tag orange">模拟打印中</span>
          </strong>
        </div>
        <div class="kv">
          <span class="muted">微信支付</span>
          <strong>
            <span v-if="runtime.payMock" class="tag orange">模拟模式</span>
            <span v-else-if="runtime.payReady" class="tag green">真实商户</span>
            <span v-else class="tag red">未配置</span>
          </strong>
        </div>
        <div class="kv">
          <span class="muted">最近打印</span>
          <strong class="small">{{ runtime.lastPrintAt || '无记录' }}</strong>
        </div>
        <div class="kv">
          <span class="muted">最近收款</span>
          <strong class="small">{{ runtime.lastPayAt || '无记录' }}</strong>
        </div>
      </div>

      <div class="row ops">
        <span class="muted small">
          现场出问题时：先点「导出诊断信息」，把生成的 txt 发过来即可定位
        </span>
        <div class="grow"></div>
        <button class="btn sm" :disabled="busy" @click="exportDiagnostics">导出诊断信息</button>
        <button class="btn sm" :disabled="busy" @click="backupDatabase">备份数据库</button>
      </div>

      <div v-if="problems.length" class="alert">
        <div v-for="(p, i) in problems" :key="i">⚠ {{ p }}</div>
      </div>
      <div v-else class="alert ok">✓ 未发现阻塞性问题</div>
    </div>

    <div class="panel block">
      <h3>本机资料</h3>
      <div class="cards">
        <div v-for="s in stats" :key="s.label" class="stat">
          <div class="stat-value">{{ s.value ?? '-' }}</div>
          <div class="muted">{{ s.label }}</div>
        </div>
      </div>
    </div>

    <div class="panel block">
      <h3>今日营业</h3>
      <div class="cards">
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.order_count ?? 0 }}</div>
          <div class="muted">开单数</div>
        </div>
        <div class="stat">
          <div class="stat-value green">¥{{ ((summary?.totals?.paid_amount || 0) / 100).toFixed(2) }}</div>
          <div class="muted">已收金额</div>
        </div>
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.pending_count ?? 0 }}</div>
          <div class="muted">待支付</div>
        </div>
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.cancelled_count ?? 0 }}</div>
          <div class="muted">已作废</div>
        </div>
      </div>
    </div>

    <div class="panel block">
      <h3>数据库表</h3>
      <div class="tables">
        <span v-for="t in db.tables || []" :key="t" class="tag">{{ t }}</span>
      </div>
      <p class="muted small mono">{{ db.file }}</p>
    </div>
  </div>
</template>

<style scoped>
.page {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.block {
  padding: 16px;
}
h3 {
  margin: 0 0 12px;
  font-size: 15px;
}
.kv-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
  gap: 10px;
}
.kv {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 8px 10px;
  background: #fafbfc;
  border-radius: var(--radius);
}
.cards {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(120px, 1fr));
  gap: 10px;
}
.stat {
  padding: 12px;
  background: #fafbfc;
  border-radius: var(--radius);
  text-align: center;
}
.stat-value {
  font-size: 22px;
  font-weight: 700;
}
.stat-value.green {
  color: var(--c-success);
}
.alert {
  margin-top: 12px;
  padding: 10px 12px;
  border-radius: var(--radius);
  background: #fdf3e3;
  color: var(--c-warn);
  font-size: 13px;
}
.alert.ok {
  background: #e6f6ee;
  color: var(--c-success);
}
.tables {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}
.small {
  font-size: 12px;
}
.ops {
  margin-top: 12px;
  padding-top: 10px;
  border-top: 1px dashed var(--c-border);
}
.danger {
  color: var(--c-danger);
}
</style>

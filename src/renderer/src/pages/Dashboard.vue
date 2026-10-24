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
/** 技术细节默认折叠：平时不需要看，展开会淹没"能不能开工"的信息 */
const showTech = ref(false)
/** 统一输出目录（诊断/备份/模拟打印都放这里） */
const outputDir = ref({ dir: '', configured: '', isDefault: true })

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
    outputDir.value = await api.app.outputDir().catch(() => outputDir.value)
    lastCheck.value = new Date().toLocaleTimeString('zh-CN')
  } catch (err) {
    toast.fromError(err, '自检失败：')
  } finally {
    busy.value = false
  }
}

/** 打开统一输出目录（诊断/备份/模拟打印都在这里） */
async function openOutputDir() {
  try {
    await api.printer.openSimulateDir()
  } catch (err) {
    toast.fromError(err, '打开目录失败：')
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
    <!-- 1. 今日营业：老板/收银员每天最关心的数字，放最上面 -->
    <div class="panel">
      <div class="row">
        <h3>今日营业</h3>
        <div class="grow"></div>
        <button class="btn sm" :disabled="busy" @click="refresh">{{ busy ? '检查中…' : '刷新' }}</button>
        <span v-if="lastCheck" class="muted tiny">上次 {{ lastCheck }}</span>
      </div>
      <div class="cards">
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.order_count ?? 0 }}</div>
          <div class="muted small">开单数</div>
        </div>
        <div class="stat">
          <div class="stat-value green">¥{{ ((summary?.totals?.paid_amount || 0) / 100).toFixed(2) }}</div>
          <div class="muted small">已收金额</div>
        </div>
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.pending_count ?? 0 }}</div>
          <div class="muted small">待支付</div>
        </div>
        <div class="stat">
          <div class="stat-value">{{ summary?.totals?.cancelled_count ?? 0 }}</div>
          <div class="muted small">已作废</div>
        </div>
      </div>
    </div>

    <!-- 2. 系统状态：营业前扫一眼就知道能不能开工 -->
    <div class="panel">
      <h3>系统状态</h3>
      <div class="kv-grid">
        <div class="kv">
          <span class="muted">运行模式</span>
          <strong>
            <span class="tag" :class="session.isDevMode ? 'orange' : 'green'">{{ session.appModeText }}</span>
          </strong>
        </div>
        <div class="kv">
          <span class="muted">磁盘剩余</span>
          <strong :class="{ 'danger-text': runtime.diskFreeMB != null && runtime.diskFreeMB < 200 }">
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

      <div v-if="problems.length" class="note err">
        <div>
          <div v-for="(p, i) in problems" :key="i">⚠ {{ p }}</div>
        </div>
      </div>
      <div v-else class="note ok"><span>✓ 未发现阻塞性问题</span></div>
    </div>

    <!-- 3. 运维工具：现场出问题时用 -->
    <div class="panel">
      <h3>运维工具</h3>
      <div class="row wrap">
        <span class="muted small">出问题时先「导出诊断信息」，把生成的文件发过来即可定位。换机器前先「备份数据库」。</span>
        <div class="grow"></div>
        <button class="btn sm" :disabled="busy" @click="exportDiagnostics">导出诊断信息</button>
        <button class="btn sm" :disabled="busy" @click="backupDatabase">备份数据库</button>
      </div>
      <div class="row out-dir">
        <span class="muted small">输出目录</span>
        <span class="mono tiny grow ellipsis" :title="outputDir.dir">{{ outputDir.dir || '-' }}</span>
        <button class="btn sm" @click="openOutputDir">打开目录</button>
      </div>
    </div>

    <!-- 4. 技术细节：平时不需要看，折叠起来保持界面干净 -->
    <div class="panel">
      <button class="fold-head" @click="showTech = !showTech">
        <h3>技术细节</h3>
        <span class="muted small">本机资料 · 数据库 · 运行环境</span>
        <div class="grow"></div>
        <span class="muted small">{{ showTech ? '收起 ▴' : '展开 ▾' }}</span>
      </button>

      <template v-if="showTech">
        <h4>本机资料</h4>
        <div class="cards">
          <div v-for="s in stats" :key="s.label" class="stat">
            <div class="stat-value">{{ s.value ?? '-' }}</div>
            <div class="muted small">{{ s.label }}</div>
          </div>
        </div>

        <h4>运行环境</h4>
        <div class="kv-grid">
          <div class="kv">
            <span class="muted">SQLite 驱动</span>
            <strong class="mono">{{ db.driver || '-' }}</strong>
          </div>
          <div class="kv">
            <span class="muted">SQLite 版本</span>
            <strong class="mono">{{ db.version || '-' }}</strong>
          </div>
          <div class="kv">
            <span class="muted">日志模式</span>
            <strong class="mono">{{ db.journal || '-' }}</strong>
          </div>
          <div class="kv">
            <span class="muted">外键约束</span>
            <strong>{{ db.foreignKeys ? '已开启' : '未开启' }}</strong>
          </div>
          <div class="kv">
            <span class="muted">结构版本</span>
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
        </div>

        <h4>数据库</h4>
        <div class="tables">
          <span v-for="t in db.tables || []" :key="t" class="tag">{{ t }}</span>
        </div>
        <p class="muted small mono">{{ db.file }}</p>
      </template>
    </div>
  </div>
</template>

<style scoped>
/* 页面骨架与 .panel/.kv/.tag/.note 的通用样式来自全局令牌，这里只留本页特有的卡片网格 */
.kv-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(200px, 1fr));
  gap: var(--sp-3);
}
.kv {
  display: flex;
  flex-direction: column;
  gap: var(--sp-1);
  padding: var(--sp-2) var(--sp-3);
  background: var(--c-subtle);
  border-radius: var(--radius);
}
.cards {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(140px, 1fr));
  gap: var(--sp-3);
}
.stat {
  padding: var(--sp-3);
  background: var(--c-subtle);
  border-radius: var(--radius);
  text-align: center;
}
.stat-value {
  font-size: var(--fs-xl);
  font-weight: 700;
}
.stat-value.green {
  color: var(--c-success);
}
.tables {
  display: flex;
  flex-wrap: wrap;
  gap: var(--sp-2);
}
/* 折叠标题：点标题整行都能展开/收起 */
.fold-head {
  display: flex;
  align-items: center;
  gap: var(--sp-2);
  width: 100%;
  border: none;
  background: transparent;
  padding: 0;
  text-align: left;
}
.note {
  margin-top: var(--sp-3);
}
.out-dir {
  margin-top: var(--sp-2);
  padding-top: var(--sp-2);
  border-top: 1px dashed var(--c-border);
}
.ellipsis {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>

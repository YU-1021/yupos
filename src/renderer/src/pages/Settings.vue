<script setup>
/**
 * 系统设置：门店信息、小票样式、微信支付参数、操作员。
 * 密钥类字段只写不读（回显为空，留空表示不修改）。
 */
import { computed, onMounted, reactive, ref } from 'vue'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const session = useSessionStore()
const toast = useToastStore()

const form = reactive({
  'app.shopName': '',
  'app.shopPhone': '',
  'app.machineNo': '',
  'app.orderNoPrefix': '',
  'app.outputDir': '',
  'receipt.title': '',
  'receipt.footer': '',
  'receipt.paperCols': 32,
  'kitchen.paperCols': 32,
  'kitchen.printRemark': true,
  'pay.defaultMode': 'static',
  'pay.enableQrPolling': true,
  'pay.allowReverseFallback': true,
  'pay.wxpay.appid': '',
  'pay.wxpay.mchId': '',
  'pay.wxpay.deviceInfo': '',
  'pay.wxpay.apiKey': '',
  'pay.wxpay.signType': 'HMAC-SHA256',
  'pay.wxpay.certFile': 'apiclient_cert.pem',
  'pay.wxpay.keyFile': 'apiclient_key.pem',
  'pay.wxpay.spbillCreateIp': '',
  // 不再由本页直接改 mock：它由顶部「运行模式」派生，避免两个开关打架
  'pay.wxpay.mock': false
})

const meta = ref({ hasApiKey: false, hasCert: false })
const operators = ref([])
const operatorForm = reactive({ id: null, name: '', password: '', role: 'cashier', is_enabled: 1 })
const busy = ref(false)

async function load() {
  const res = await api.setting.all()
  const cfg = res.config
  form['app.shopName'] = cfg.app.shopName
  form['app.shopPhone'] = cfg.app.shopPhone
  form['app.machineNo'] = cfg.app.machineNo
  form['app.orderNoPrefix'] = cfg.app.orderNoPrefix
  form['app.outputDir'] = cfg.app.outputDir || ''
  form['receipt.title'] = cfg.receipt.title
  form['receipt.footer'] = cfg.receipt.footer
  form['receipt.paperCols'] = cfg.receipt.paperCols
  form['kitchen.paperCols'] = cfg.kitchen.paperCols
  form['kitchen.printRemark'] = cfg.kitchen.printRemark
  form['pay.defaultMode'] = cfg.pay.defaultMode
  form['pay.enableQrPolling'] = cfg.pay.enableQrPolling
  form['pay.allowReverseFallback'] = cfg.pay.allowReverseFallback
  form['pay.wxpay.appid'] = cfg.pay.wxpay.appid
  form['pay.wxpay.mchId'] = cfg.pay.wxpay.mchId
  form['pay.wxpay.deviceInfo'] = cfg.pay.wxpay.deviceInfo
  form['pay.wxpay.apiKey'] = ''
  form['pay.wxpay.signType'] = cfg.pay.wxpay.signType
  form['pay.wxpay.certFile'] = cfg.pay.wxpay.certFile
  form['pay.wxpay.keyFile'] = cfg.pay.wxpay.keyFile
  form['pay.wxpay.spbillCreateIp'] = cfg.pay.wxpay.spbillCreateIp
  form['pay.wxpay.mock'] = cfg.pay.wxpay.mock
  meta.value = { hasApiKey: cfg.pay.wxpay.hasApiKey, hasCert: cfg.pay.wxpay.hasCert }

  operators.value = await api.session.list()
}

async function saveAll() {
  busy.value = true
  try {
    // mock 由「运行模式」派生，不能随本页表单一起提交，
    // 否则保存会把模式刚铺设的派生值覆盖回旧值（两个开关打架）
    const { 'pay.wxpay.mock': _ignored, ...payload } = form
    const res = await api.setting.setMany(payload)
    toast.success(`已保存 ${res.changed.length} 项配置`)
    await session.bootstrap()
    await load()
    await loadOutputDir()
    await loadMode()
  } catch (err) {
    toast.fromError(err, '保存失败：')
  } finally {
    busy.value = false
  }
}

async function resetAll() {
  if (!confirm('恢复默认配置？数据库中的订单与菜品不会受影响，重启后生效。')) return
  try {
    const res = await api.setting.reset()
    toast.success(`已清除 ${res.cleared} 项配置覆盖（含运行模式，将回到默认的生产模式）`)
    await load()
    await loadMode()
  } catch (err) {
    toast.fromError(err, '重置失败：')
  }
}

/** 运行模式（生产/模拟）—— 单一开关，派生打印与支付的真实性 */
const appMode = ref({ mode: 'prod', modeText: '生产模式', mock: false, simulate: false })
/** 统一输出目录（诊断/备份/模拟打印），由主进程解析，界面只显示 */
const outputDir = ref({ dir: '', configured: '', isDefault: true })
const outputDirHint = computed(() => outputDir.value.dir || '桌面\\yupos-诊断')

async function openOutputDir() {
  try {
    await api.printer.openSimulateDir()
  } catch (err) {
    toast.fromError(err, '打开目录失败：')
  }
}

async function loadMode() {
  try {
    appMode.value = await api.setting.mode()
  } catch {
    /* 读不到就按生产模式显示，安全默认 */
  }
}

async function loadOutputDir() {
  try {
    outputDir.value = await api.outputDir()
  } catch {
    /* 读不到就不显示，不影响使用 */
  }
}

/**
 * 切换运行模式。
 * 刻意在这里做强确认：误切到生产模式意味着下一单就会真扣款、真出纸。
 */
async function switchMode(mode) {
  if (mode === appMode.value.mode) return
  const toProd = mode === 'prod'
  const ok = confirm(
    toProd
      ? '切换到【生产模式】？\n\n' +
        '· 小票与厨房单将送到真实打印机\n' +
        '· 微信收款将走真实商户，会产生真实扣款\n\n' +
        '确认当前已配置好打印机与微信商户号。\n\n继续切换吗？'
      : '切换到【模拟模式】？\n\n' +
        '· 小票不再送打印机，改为写成桌面 txt\n' +
        '· 微信收款走本地模拟，不会产生真实扣款\n\n' +
        '适合培训与流程演练。\n\n继续切换吗？'
  )
  if (!ok) return
  busy.value = true
  try {
    const res = await api.setting.setMode(mode)
    appMode.value = res
    toast.success(res.message)
    await load()
    // 顶部状态栏与收银页的可用性提示随之刷新
    await session.refreshAppInfo()
  } catch (err) {
    toast.fromError(err, '切换失败：')
  } finally {
    busy.value = false
  }
}

function editOperator(row) {  Object.assign(operatorForm, {
    id: row.id,
    name: row.name,
    password: '',
    role: row.role,
    is_enabled: row.is_enabled
  })
}

function resetOperator() {
  Object.assign(operatorForm, { id: null, name: '', password: '', role: 'cashier', is_enabled: 1 })
}

async function saveOperator() {
  if (!operatorForm.name.trim()) {
    toast.warn('请输入操作员名称')
    return
  }
  try {
    await api.session.save({
      id: operatorForm.id || undefined,
      name: operatorForm.name.trim(),
      password: operatorForm.password || undefined,
      role: operatorForm.role,
      is_enabled: operatorForm.is_enabled
    })
    toast.success('操作员已保存')
    resetOperator()
    await load()
  } catch (err) {
    toast.fromError(err, '保存失败：')
  }
}

async function removeOperator(row) {
  if (!confirm(`确定删除操作员「${row.name}」？`)) return
  try {
    await api.session.remove(row.id)
    toast.success('已删除')
    await load()
  } catch (err) {
    toast.fromError(err, '删除失败：')
  }
}

onMounted(async () => {
  await load()
  await loadMode()
  await loadOutputDir()
})
</script>

<template>
  <div class="page page-scroll">
    <div class="cols">
      <div class="panel">
        <h3>门店信息</h3>
        <div class="form-grid">
          <div class="field">
            <label>门店名称</label>
            <input v-model="form['app.shopName']" />
          </div>
          <div class="field">
            <label>联系电话</label>
            <input v-model="form['app.shopPhone']" />
          </div>
          <div class="field">
            <label>机器号（device_info）</label>
            <input v-model="form['app.machineNo']" />
          </div>
          <div class="field">
            <label>单号前缀</label>
            <input v-model="form['app.orderNoPrefix']" maxlength="3" />
          </div>
          <div class="field span-2">
            <label>诊断/备份输出目录</label>
            <div class="row">
              <input v-model="form['app.outputDir']" class="grow" :placeholder="outputDirHint" />
              <button class="btn sm" type="button" @click="openOutputDir">打开目录</button>
            </div>
            <span class="faint tiny">
              诊断信息、数据备份、模拟打印的小票都放这里；留空 = {{ outputDirHint }}
            </span>
          </div>
        </div>

        <h4>小票与厨房单</h4>
        <div class="form-grid">
          <div class="field">
            <label>小票标题</label>
            <input v-model="form['receipt.title']" />
          </div>
          <div class="field">
            <label>小票页脚</label>
            <input v-model="form['receipt.footer']" />
          </div>
          <div class="field">
            <label>小票纸宽</label>
            <select v-model.number="form['receipt.paperCols']">
              <option :value="32">58mm（32 列）</option>
              <option :value="48">80mm（48 列）</option>
            </select>
          </div>
          <div class="field">
            <label>厨房单纸宽</label>
            <select v-model.number="form['kitchen.paperCols']">
              <option :value="32">58mm（32 列）</option>
              <option :value="48">80mm（48 列）</option>
            </select>
          </div>
          <div class="field">
            <label>厨房单是否打印菜品备注</label>
            <select v-model="form['kitchen.printRemark']">
              <option :value="true">打印备注（少辣 / 免葱等）</option>
              <option :value="false">不打印备注</option>
            </select>
          </div>
        </div>

        <div class="note">
          <span>
            厨房单**只能手动出**：开单、加菜、退菜都只落库，由操作员按「出单到厨房」决定何时出纸，
            系统不会在保存订单时自动打印。
          </span>
        </div>
      </div>

      <div class="panel">
        <h3>微信支付（商户版 v2）</h3>
        <div class="note" :class="appMode.mock ? 'warn' : form['pay.wxpay.appid'] ? 'ok' : 'err'">
          <span v-if="appMode.mock">
            当前是模拟模式，不会产生真实扣款。下面的商户号配置在切到生产模式后才会真正使用。
          </span>
          <span v-else-if="form['pay.wxpay.appid']">
            已配置 appid={{ form['pay.wxpay.appid'] }}，密钥{{ meta.hasApiKey ? '已保存' : '未设置' }}。
          </span>
          <span v-else>尚未配置，付款码支付与静态码出码均不可用。</span>
        </div>

        <div class="form-grid">
          <!-- 运行模式：决定打印与支付是否动真格。放在这里（支付配置旁）而不是页面顶部 -->
          <div class="field">
            <label>运行模式</label>
            <div class="row">
              <div class="switch">
                <button :class="{ on: appMode.mode === 'prod' }" :disabled="busy" @click="switchMode('prod')">
                  生产模式
                </button>
                <button :class="{ on: appMode.mode === 'dev' }" :disabled="busy" @click="switchMode('dev')">
                  模拟模式
                </button>
              </div>
              <span class="tag" :class="appMode.mode === 'dev' ? 'orange' : 'green'">{{ appMode.modeText }}</span>
            </div>
            <span class="faint tiny">
              {{ appMode.simulate ? '打印：写成桌面 txt' : '打印：送真实打印机' }} ·
              {{ appMode.mock ? '收款：本地模拟，不扣款' : '收款：真实商户，会扣款' }} ·
              两种模式共用同一份数据（菜单/订单/操作员相同）
            </span>
          </div>

          <div class="field">
            <label>收款模式</label>
            <select v-model="form['pay.defaultMode']">
              <option value="static">静态码（主扫，收银员人工确认）</option>
              <option value="micropay">付款码（被扫，调用 micropay）</option>
            </select>
          </div>
          <div class="field">
            <label>AppID</label>
            <input v-model="form['pay.wxpay.appid']" placeholder="wx 开头的 18 位" />
          </div>
          <div class="field">
            <label>商户号 mch_id</label>
            <input v-model="form['pay.wxpay.mchId']" />
          </div>
          <div class="field">
            <label>APIv2 密钥 {{ meta.hasApiKey ? '（已保存，留空不修改）' : '' }}</label>
            <input v-model="form['pay.wxpay.apiKey']" type="password" placeholder="商户平台设置的 32 位密钥" />
          </div>
          <div class="field">
            <label>签名类型</label>
            <select v-model="form['pay.wxpay.signType']">
              <option value="HMAC-SHA256">HMAC-SHA256</option>
              <option value="MD5">MD5</option>
            </select>
          </div>
          <div class="field">
            <label>终端设备号 device_info</label>
            <input v-model="form['pay.wxpay.deviceInfo']" />
          </div>
          <div class="field">
            <label>本机出口 IP（spbill_create_ip）</label>
            <input v-model="form['pay.wxpay.spbillCreateIp']" :placeholder="session.appInfo?.net?.localIPv4" />
          </div>
          <div class="field">
            <label>证书文件名（撤销/退款用）</label>
            <input v-model="form['pay.wxpay.certFile']" />
          </div>
          <div class="field">
            <label>证书密钥文件名</label>
            <input v-model="form['pay.wxpay.keyFile']" />
          </div>
          <div class="field">
            <label>允许撤销降级为人工处理</label>
            <select v-model="form['pay.allowReverseFallback']">
              <option :value="true">允许（缺证书时提示人工核对）</option>
              <option :value="false">不允许（直接报错）</option>
            </select>
          </div>
          <!-- 是否走真实商户由顶部「运行模式」统一决定，这里不再单独开关 -->
        </div>

        <div class="row" style="justify-content: flex-end; margin-top: 12px">
          <button class="btn" @click="resetAll">恢复默认</button>
          <button class="btn primary" :disabled="busy" @click="saveAll">
            {{ busy ? '保存中…' : '保存全部设置' }}
          </button>
        </div>
      </div>
    </div>

    <div class="panel">
      <h3>操作员</h3>
      <div class="op-cols">
        <table class="grid">
          <thead>
            <tr>
              <th>名称</th>
              <th style="width: 90px">角色</th>
              <th style="width: 90px">口令</th>
              <th style="width: 90px">状态</th>
              <th style="width: 160px">最近登录</th>
              <th style="width: 120px"></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="o in operators" :key="o.id">
              <td>{{ o.name }}</td>
              <td>{{ o.role === 'manager' ? '店长' : '收银员' }}</td>
              <td>{{ o.has_password ? '已设置' : '未设置' }}</td>
              <td><span class="tag" :class="o.is_enabled ? 'blue' : 'red'">{{ o.is_enabled ? '启用' : '停用' }}</span></td>
              <td class="muted small">{{ o.last_login_at || '—' }}</td>
              <td>
                <button class="btn sm" @click="editOperator(o)">编辑</button>
                <button class="btn sm danger" @click="removeOperator(o)">删除</button>
              </td>
            </tr>
          </tbody>
        </table>

        <div class="op-form">
          <h4>{{ operatorForm.id ? '编辑操作员' : '新增操作员' }}</h4>
          <div class="field">
            <label>名称</label>
            <input v-model="operatorForm.name" />
          </div>
          <div class="field">
            <label>口令（留空不修改）</label>
            <input v-model="operatorForm.password" type="password" />
          </div>
          <div class="field">
            <label>角色</label>
            <select v-model="operatorForm.role">
              <option value="cashier">收银员</option>
              <option value="manager">店长</option>
            </select>
          </div>
          <div class="field">
            <label>状态</label>
            <select v-model.number="operatorForm.is_enabled">
              <option :value="1">启用</option>
              <option :value="0">停用</option>
            </select>
          </div>
          <div class="row" style="justify-content: flex-end">
            <button class="btn" @click="resetOperator">重置</button>
            <button class="btn primary" @click="saveOperator">保存</button>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
/* 页面骨架、.panel、.field、.form-grid、.note、.switch、.tag、h3/h4 全部来自全局设计令牌，
   这里只留本页特有的两栏比例与操作员区布局 */
.cols {
  display: grid;
  grid-template-columns: 1fr 1fr;
  align-items: start;
}
.note {
  margin-bottom: var(--sp-3);
}
/* 操作员区：左边列表、右边编辑表单 */
.op-cols {
  display: grid;
  grid-template-columns: 1fr 300px;
  gap: var(--sp-4);
  align-items: start;
}
.op-form {
  display: flex;
  flex-direction: column;
  gap: var(--sp-3);
  background: var(--c-subtle);
  padding: var(--sp-3);
  border-radius: var(--radius);
}
</style>

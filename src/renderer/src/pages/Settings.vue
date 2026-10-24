<script setup>
/**
 * 系统设置：门店信息、小票样式、微信支付参数、操作员。
 * 密钥类字段只写不读（回显为空，留空表示不修改）。
 */
import { onMounted, reactive, ref } from 'vue'
import api from '../api/index.js'
import { useSessionStore, useToastStore } from '../stores/app.js'

const session = useSessionStore()
const toast = useToastStore()

const form = reactive({
  'app.shopName': '',
  'app.shopPhone': '',
  'app.machineNo': '',
  'app.orderNoPrefix': '',
  'receipt.title': '',
  'receipt.footer': '',
  'receipt.paperCols': 32,
  'kitchen.paperCols': 32,
  'kitchen.autoPrintOnOrder': true,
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
  form['receipt.title'] = cfg.receipt.title
  form['receipt.footer'] = cfg.receipt.footer
  form['receipt.paperCols'] = cfg.receipt.paperCols
  form['kitchen.paperCols'] = cfg.kitchen.paperCols
  form['kitchen.autoPrintOnOrder'] = cfg.kitchen.autoPrintOnOrder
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
    const res = await api.setting.setMany({ ...form })
    toast.success(`已保存 ${res.changed.length} 项配置`)
    await session.bootstrap()
    await load()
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
    toast.success(`已清除 ${res.cleared} 项配置覆盖`)
    await load()
  } catch (err) {
    toast.fromError(err, '重置失败：')
  }
}

function editOperator(row) {
  Object.assign(operatorForm, {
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

onMounted(load)
</script>

<template>
  <div class="page">
    <div class="cols">
      <div class="panel">
        <h3>门店信息</h3>
        <div class="form">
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
        </div>

        <h3 style="margin-top: 16px">小票与厨房单</h3>
        <div class="form">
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
            <label>下单后自动打厨房单</label>
            <select v-model="form['kitchen.autoPrintOnOrder']">
              <option :value="true">自动打印</option>
              <option :value="false">手动打印</option>
            </select>
          </div>
        </div>
      </div>

      <div class="panel">
        <h3>微信支付（商户版 v2）</h3>
        <div class="banner" :class="form['pay.wxpay.mock'] ? 'warn' : form['pay.wxpay.appid'] ? 'ok' : ''">
          <span v-if="form['pay.wxpay.mock']">当前为模拟模式，不会产生真实扣款，用于流程自测。</span>
          <span v-else-if="form['pay.wxpay.appid']">
            已配置 appid={{ form['pay.wxpay.appid'] }}，密钥{{ meta.hasApiKey ? '已保存' : '未设置' }}。
          </span>
          <span v-else>尚未配置，付款码支付与静态码出码均不可用。</span>
        </div>

        <div class="form">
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
          <div class="field">
            <label>本地模拟模式</label>
            <select v-model="form['pay.wxpay.mock']">
              <option :value="true">开启（无真实商户号时自测）</option>
              <option :value="false">关闭（使用真实商户号）</option>
            </select>
          </div>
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
.page {
  display: flex;
  flex-direction: column;
  gap: 12px;
}
.cols {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 12px;
  align-items: start;
}
.panel {
  padding: 14px;
}
h3 {
  margin: 0 0 10px;
  font-size: 15px;
}
h4 {
  margin: 0;
  font-size: 14px;
}
.form {
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.field input,
.field select {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.banner {
  padding: 8px 10px;
  border-radius: var(--radius);
  background: #fdecea;
  color: var(--c-danger);
  font-size: 13px;
  margin-bottom: 10px;
}
.banner.warn {
  background: #fdf3e3;
  color: var(--c-warn);
}
.banner.ok {
  background: #e6f6ee;
  color: var(--c-success);
}
.op-cols {
  display: grid;
  grid-template-columns: 1fr 300px;
  gap: 16px;
  align-items: start;
}
.op-form {
  display: flex;
  flex-direction: column;
  gap: 10px;
  background: #fafbfc;
  padding: 12px;
  border-radius: var(--radius);
}
.op-form input,
.op-form select {
  border: 1px solid var(--c-border);
  border-radius: var(--radius);
  padding: 7px 10px;
}
.small {
  font-size: 12px;
}
</style>

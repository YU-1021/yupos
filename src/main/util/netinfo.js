/**
 * 本机网络信息：微信 spbill_create_ip 必须填写调用接口的机器 IP。
 * 注意：spbill_create_ip 官方要求为公网 IP；门店出口为 NAT/专线时，
 * 若微信侧校验严格，请在 config/app.config.json 里显式配置 spbillCreateIp。
 */

import os from 'node:os'

/** 返回本机第一个非回环、非 link-local 的 IPv4 */
export function localIPv4() {
  const ifaces = os.networkInterfaces()
  const candidates = []
  for (const [name, list] of Object.entries(ifaces)) {
    for (const info of list || []) {
      if (info.family !== 'IPv4' || info.internal) continue
      if (info.address.startsWith('169.254.')) continue
      candidates.push({ name, address: info.address })
    }
  }
  // 优先物理网卡（常见命名：以太网 / WLAN / Ethernet / Wi-Fi），跳过虚拟网卡
  const virtualHint = /(virtual|vmware|vbox|hyper-?v|loopback|bluetooth|docker|wsl)/i
  const physical = candidates.find((c) => !virtualHint.test(c.name))
  return (physical || candidates[0])?.address || '127.0.0.1'
}

export function hostname() {
  return os.hostname()
}

export function platformInfo() {
  return {
    platform: process.platform,
    arch: process.arch,
    hostname: os.hostname(),
    release: os.release(),
    node: process.versions.node,
    electron: process.versions.electron || null,
    chrome: process.versions.chrome || null
  }
}

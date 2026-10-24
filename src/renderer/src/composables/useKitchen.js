/**
 * 厨房出单与补打的共用逻辑。
 *
 * 点单页的订单详情、收银页都要用，抽成 composable 避免两处各写一遍。
 * 语义边界（主进程侧已固化）：
 *   sendKitchen  只出**还没出过工单**的内容，重复点不会重复出纸
 *   reprint      按工单补打，内容取快照，不改动任何业务数据
 */

import { ref } from 'vue'
import api from '../api/index.js'
import { useToastStore } from '../stores/app.js'
import { printTextDocuments } from '../utils/printWindow.js'
export function useKitchen() {
  const toast = useToastStore()
  const tickets = ref([])
  const failedCount = ref(0)
  const busyLabel = ref('')

  async function loadTickets(orderId) {
    if (!orderId) {
      tickets.value = []
      failedCount.value = 0
      return
    }
    try {
      const res = await api.print.ticketList({ orderId })
      tickets.value = res.rows
      failedCount.value = res.failed
    } catch {
      tickets.value = []
      failedCount.value = 0
    }
  }

  /** 把主进程返回的内容交给系统打印兜底（RAW 打不出来时才有 content） */
  async function fallbackPrint(docs) {
    const list = docs.filter((d) => d.content)
    if (!list.length) return false
    await printTextDocuments(list)
    return true
  }

  /**
   * 出单到厨房：只出未出过的内容
   * @param {{ orderId:number, types?:string[], label?:string, operatorId?:number }} opts
   *   types 不传 = 首单未打部分 + 未出单的加菜退菜一起出
   */
  async function sendKitchen({ orderId, types, label = '厨房单', operatorId }) {
    if (!orderId) return null
    busyLabel.value = label
    try {
      const res = types
        ? await api.print.kitchenChange({ orderId, changeType: types[0], operatorId })
        : await api.print.kitchen({ orderId, operatorId })

      const docs = (res.tickets || []).map((t) => ({
        content: t.content,
        title: t.printerName ? `${label}-${t.printerName}` : label
      }))
      const usedFallback = await fallbackPrint(docs)

      if (res.skipped) toast.info(res.message)
      else if (res.printed) toast.success(`${label}已送厨房（${res.tickets.length} 张）`)
      else toast.warn(res.message)
      if (usedFallback && res.printed) toast.info('同时用系统打印兜底了一份')
      if (res.failed) toast.warn(`有 ${res.failed} 张没打出来，可用下方工单列表补打`)

      await loadTickets(orderId)
      return res
    } catch (err) {
      toast.fromError(err, `${label}打印失败：`)
      return null
    } finally {
      busyLabel.value = ''
    }
  }

  /** 补打指定工单 */
  async function reprint(ticket, operatorId) {
    if (!ticket) return
    busyLabel.value = `补打 ${ticket.ticket_no}`
    try {
      const res = await api.print.ticketReprint({ ticketId: ticket.id, operatorId })
      if (res.fallback && res.content) {
        await fallbackPrint([{ content: res.content, title: `${res.label}-${res.ticketNo}` }])
        toast.warn(res.message || '已改用系统打印')
      } else if (res.printed) {
        toast.success(`已补打 ${res.ticketNo}`)
      } else {
        toast.warn(res.message || '补打未完成')
      }
      await loadTickets(ticket.order_id)
      return res
    } catch (err) {
      toast.fromError(err, '补打失败：')
      return null
    } finally {
      busyLabel.value = ''
    }
  }

  return { tickets, failedCount, busyLabel, loadTickets, sendKitchen, reprint }
}

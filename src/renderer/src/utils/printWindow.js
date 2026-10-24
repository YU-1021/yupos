/**
 * 小票/厨房单的打印承载窗口（渲染进程侧）。
 *
 * 背景：P4 阶段才会在主进程实现 ESC/POS 排版与 RAW 投递。
 * 在此之前，若完全不给打印通路，收银流程就无法形成闭环（开单后没法通知厨房）。
 * 因此这里提供一个**临时但可用**的兜底：在主进程生成好纯文本内容后，
 * 由渲染进程开一个隐藏窗口，用系统打印对话框静默打印到指定打印机。
 *
 * 约束：
 * - 一旦主进程的 ESC/POS 实现就绪，调用方应优先走它（见 autoPrintKitchen 的处理顺序）；
 * - 本函数只负责"把文本打到纸上"，不做排版业务判断。
 */

/**
 * 取回主进程生成的打印内容并投递到打印机。
 * @param {{ content?: string, printerName?: string, paperCols?: number, title?: string }} payload
 * @returns {Promise<{ printed: boolean, message: string }>}
 */
export async function printTextDocument(payload = {}) {
  const content = payload.content
  if (!content) return { printed: false, message: '无打印内容' }
  return openAndPrint(content, payload)
}

/**
 * 厨房单：优先走主进程 ESC/POS（P4 实现）；未实现时由调用方提示手工通知厨房。
 * 这里直接把主进程返回的 content 打印出来（若已提供）。
 */
export async function printKitchenTicket(res) {
  if (!res?.content) return { printed: false, message: '厨房单内容为空' }
  return openAndPrint(res.content, { title: '厨房单' })
}

/**
 * 批量投递多张单据（厨房单可能同时出"首单 + 加菜单 + 退菜单"多张）。
 * @param {Array<{content:string, title?:string, printerName?:string}>} docs
 */
export async function printTextDocuments(docs = []) {
  const valid = docs.filter((d) => d?.content)
  if (!valid.length) return { printed: false, message: '无打印内容' }
  // 逐张串行：并发弹多个打印窗口在收银机上容易互相抢焦点
  for (const doc of valid) {
    // eslint-disable-next-line no-await-in-loop
    await openAndPrint(doc.content, { title: doc.title || '小票', printerName: doc.printerName })
  }
  return { printed: true, message: `已提交 ${valid.length} 张打印` }
}

function openAndPrint(text, { title = '小票', printerName } = {}) {
  return new Promise((resolve) => {
    const cols = Number(text.cols) || 32
    const html = buildHtml(text, { title, cols })
    const win = window.open('', '_blank', 'width=420,height=640')
    if (!win) {
      resolve({ printed: false, message: '打印窗口被拦截，请允许弹出窗口' })
      return
    }
    win.document.write(html)
    win.document.close()
    // 等字体与布局就绪再打印，否则容易打出空白页
    win.onload = () => {
      try {
        win.focus()
        win.print()
        resolve({ printed: true, message: '已提交打印' })
      } catch (err) {
        resolve({ printed: false, message: err?.message || '打印失败' })
      } finally {
        setTimeout(() => win.close(), 1500)
      }
    }
  })
}

function escapeHtml(s) {
  return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c])
}

function buildHtml(text, { title, cols }) {
  const body = String(text)
    .split('\n')
    .map((line) => (line.trim() === '' ? '<div class="sp"></div>' : `<pre>${escapeHtml(line)}</pre>`))
    .join('')
  return `<!doctype html>
<html><head><meta charset="utf-8"><title>${escapeHtml(title)}</title>
<style>
  @page { size: ${cols === 48 ? '80mm' : '58mm'} auto; margin: 0; }
  * { margin: 0; padding: 0; box-sizing: border-box; }
  body {
    width: ${cols === 48 ? '72mm' : '48mm'};
    padding: 2mm 1mm;
    font-family: 'SimSun', 'Microsoft YaHei', monospace;
    font-size: 11px;
    line-height: 1.35;
    color: #000;
  }
  pre { white-space: pre; font-family: inherit; font-size: 11px; }
  .sp { height: 6px; }
</style></head>
<body>${body}</body></html>`
}

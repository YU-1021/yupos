/**
 * 环境探针（在 Electron 主进程真实运行时中执行）。
 *
 * 目的：确认两件影响选型的事——
 *   1) Electron 内置的 Node 版本
 *   2) node:sqlite 是否可用（可用则完全无需原生编译模块）
 *
 * 用法：
 *   先构建（npm run build），再执行：
 *   npx electron out/probe.cjs
 */

const { app, ipcMain } = require('electron')
const fs = require('node:fs')
const path = require('node:path')
const os = require('node:os')

function probeSqlite() {
  try {
    const { DatabaseSync } = require('node:sqlite')
    const file = path.join(os.tmpdir(), `yupos-probe-${Date.now()}.db`)
    const db = new DatabaseSync(file)
    db.exec('PRAGMA journal_mode = WAL')
    db.exec('CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT, amount INTEGER)')
    db.prepare('INSERT INTO t (name, amount) VALUES (?, ?)').run('蒜蓉小龙虾', 16800)
    const rows = db.prepare('SELECT * FROM t').all()
    const journal = db.prepare('PRAGMA journal_mode').get()
    const version = db.prepare('SELECT sqlite_version() AS v').get()
    db.close()
    try {
      fs.unlinkSync(file)
      fs.unlinkSync(`${file}-wal`)
      fs.unlinkSync(`${file}-shm`)
    } catch {
      /* 忽略 */
    }
    return { ok: true, rows, journal, version }
  } catch (err) {
    return { ok: false, message: err?.message, code: err?.code }
  }
}

const report = {
  electron: process.versions.electron,
  node: process.versions.node,
  chrome: process.versions.chrome,
  v8: process.versions.v8,
  platform: `${process.platform}-${process.arch}`,
  os: os.release(),
  sqlite: probeSqlite()
}

app.whenReady().then(() => {
  ipcMain.handle('probe:report', () => report)
  fs.writeFileSync(
    path.join(process.cwd(), 'probe-report.json'),
    JSON.stringify(report, null, 2),
    'utf8'
  )
  console.log('PROBE_REPORT ' + JSON.stringify(report))
  app.quit()
})

app.on('window-all-closed', () => app.quit())

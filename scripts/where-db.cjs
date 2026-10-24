/**
 * 只读探针：打印"若以当前 packaged 应用形态运行，userData 目录会落在哪里"。
 *
 * 背景：Electron 的 userData = %APPDATA%/<name>，name 默认取 package.json 的 name，
 * 但 electron-builder 打包时通常设为 productName。开发态与安装态可能落在两个不同目录，
 * 这直接影响数据备份与排障，因此必须实测确认而不能凭推测。
 */

const { app } = require('electron')
const fs = require('node:fs')
const path = require('node:path')

const pkgPath = path.join(
  process.cwd(),
  'release',
  '0.1.0',
  'win-unpacked',
  'resources',
  'app.asar'
)

let pkgName = null
let pkgProduct = null
try {
  // 运行环境支持 require asar 内的 package.json
  const pkg = require(path.join(process.cwd(), 'package.json'))
  pkgName = pkg.name
  pkgProduct = pkg.productName
} catch (err) {
  pkgName = `读取失败: ${err.message}`
}

const report = {
  defaultAppName: app.getName(),
  userData: app.getPath('userData'),
  appData: app.getPath('appData'),
  logs: app.getPath('logs'),
  packageName: pkgName,
  packageProductName: pkgProduct,
  dbPath: path.join(app.getPath('userData'), 'data', 'yupos.db'),
  asarExists: fs.existsSync(pkgPath)
}
console.log(JSON.stringify(report, null, 2))
app.quit()

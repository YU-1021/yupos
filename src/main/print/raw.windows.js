/**
 * Windows 原生 RAW 打印投递（零原生模块、零打印机 SDK）。
 *
 * 原理：自建 ESC/POS 字节 → 写临时 .prn → PowerShell 内联 C#
 *       调用 winspool.drv 的 OpenPrinter/StartDocPrinter/WritePrinter 以 RAW 类型投递。
 * 兼容性：Windows 7 SP1+（PowerShell 2.0+ 自带 .NET），无需安装任何驱动 SDK。
 *
 * 参考：example/xiyin-cashier-front-end-client-master/electron/escposPrinter.js
 */

import { execFile } from 'node:child_process'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { promisify } from 'node:util'
import { printError } from '../util/errors.js'
import { CMD, createBuilder } from './escpos.js'

const execFileAsync = promisify(execFile)

/** 内联 C# + WritePrinter 的投递脚本；-P 打印机名，-F 数据文件 */
const RAW_SCRIPT = `param([string]$P, [string]$F)
$ErrorActionPreference = 'Stop'
$bytes = [System.IO.File]::ReadAllBytes($F)
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class YuposRaw {
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern bool OpenPrinter(string n, out IntPtr h, IntPtr d);
    [DllImport("winspool.drv", SetLastError=true)]
    public static extern bool ClosePrinter(IntPtr h);
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern int StartDocPrinter(IntPtr h, int lv, ref DOCINFOA di);
    [DllImport("winspool.drv", SetLastError=true)]
    public static extern bool EndDocPrinter(IntPtr h);
    [DllImport("winspool.drv", SetLastError=true)]
    public static extern bool StartPagePrinter(IntPtr h);
    [DllImport("winspool.drv", SetLastError=true)]
    public static extern bool EndPagePrinter(IntPtr h);
    [DllImport("winspool.drv", SetLastError=true)]
    public static extern bool WritePrinter(IntPtr h, IntPtr p, int c, out int w);
}
[StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
public struct DOCINFOA { public string pDocName; public string pOutputFile; public string pDataType; }
'@
$ptr = [Runtime.InteropServices.Marshal]::AllocHGlobal($bytes.Length)
[Runtime.InteropServices.Marshal]::Copy($bytes, 0, $ptr, $bytes.Length)
$h = [IntPtr]::Zero
if (-not [YuposRaw]::OpenPrinter($P, [ref]$h, [IntPtr]::Zero)) {
  [Runtime.InteropServices.Marshal]::FreeHGlobal($ptr)
  throw "无法打开打印机: $P (请检查名称与 Print Spooler 服务)"
}
try {
  $di = New-Object DOCINFOA
  $di.pDocName = 'YuposReceipt'
  $di.pDataType = 'RAW'
  if ([YuposRaw]::StartDocPrinter($h, 1, [ref]$di) -eq 0) { throw 'StartDocPrinter 失败' }
  [YuposRaw]::StartPagePrinter($h) | Out-Null
  $written = 0
  [YuposRaw]::WritePrinter($h, $ptr, $bytes.Length, [ref]$written) | Out-Null
  if ($written -ne $bytes.Length) { throw "写入字节数不符: $written/$($bytes.Length)" }
  [YuposRaw]::EndPagePrinter($h) | Out-Null
  [YuposRaw]::EndDocPrinter($h) | Out-Null
} finally {
  [YuposRaw]::ClosePrinter($h) | Out-Null
  [Runtime.InteropServices.Marshal]::FreeHGlobal($ptr)
}
`

/** 列出系统打印机（USB / 网络 / 虚拟打印机） */
const LIST_SCRIPT = `$ErrorActionPreference='SilentlyContinue'
Get-CimInstance -ClassName Win32_Printer |
  Where-Object { $_.Name } |
  Select-Object @{n='name';e={$_.Name}},
                @{n='driver';e={$_.DriverName}},
                @{n='port';e={$_.PortName}},
                @{n='isDefault';e={[bool]$_.Default}},
                @{n='status';e={$_.PrinterStatus}},
                @{n='workOffline';e={[bool]$_.WorkOffline}},
                @{n='shared';e={[bool]$_.Shared}} |
  ConvertTo-Json -Compress
`

const TEMP_PREFIX = 'yupos-print-'

function powershellPath() {
  const systemRoot = process.env.SystemRoot || 'C:\\Windows'
  const pwsh = path.join(systemRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe')
  return fs.existsSync(pwsh) ? pwsh : 'powershell.exe'
}

/** 独立临时文件，避免并发打印互相覆盖 */
function tempFile(ext) {
  const dir = path.join(os.tmpdir(), 'yupos')
  fs.mkdirSync(dir, { recursive: true })
  return path.join(dir, `${TEMP_PREFIX}${Date.now()}-${Math.random().toString(36).slice(2, 8)}${ext}`)
}

/**
 * 投递 RAW 数据到指定 Windows 打印机。
 * @param {string} printerName
 * @param {Buffer} buffer ESC/POS 字节
 * @param {{ timeoutMs?: number, docName?: string }} [opts]
 * @returns {Promise<{printerName:string, bytes:number, costMs:number}>}
 */
export async function printRaw(printerName, buffer, opts = {}) {
  const name = String(printerName || '').trim()
  if (!name) throw printError('未指定打印机名称')
  if (!buffer?.length) throw printError('打印内容为空')
  if (process.platform !== 'win32') {
    throw printError('RAW 打印当前仅支持 Windows')
  }

  const started = Date.now()
  const dataFile = tempFile('.prn')
  const scriptFile = tempFile('.ps1')
  const cleanup = () => {
    for (const f of [dataFile, scriptFile]) {
      try {
        fs.unlinkSync(f)
      } catch {
        /* 忽略清理失败 */
      }
    }
  }

  try {
    fs.writeFileSync(dataFile, buffer)
    fs.writeFileSync(scriptFile, RAW_SCRIPT, 'utf8')

    await execFileAsync(
      powershellPath(),
      [
        '-NonInteractive',
        '-NoProfile',
        '-ExecutionPolicy',
        'Bypass',
        '-File',
        scriptFile,
        '-P',
        name,
        '-F',
        dataFile
      ],
      { timeout: opts.timeoutMs ?? 20000, windowsHide: true, maxBuffer: 4 * 1024 * 1024 }
    )
    return { printerName: name, bytes: buffer.length, costMs: Date.now() - started }
  } catch (err) {
    const detail = String(err?.stderr || err?.stdout || err?.message || '').trim()
    throw printError(`打印失败（${name}）：${detail || '未知错误'}`, detail)
  } finally {
    cleanup()
  }
}

/** 通过打印机驱动弹开钱箱（ESC p） */
export async function openCashDrawer(printerName, pin = 0) {
  const b = createBuilder({ paperCols: 32 })
  b.raw(pin === 1 ? CMD.CASH_DRAWER_5 : CMD.CASH_DRAWER_2)
  return printRaw(printerName, b.build())
}

/** 系统打印机列表 */
export async function listSystemPrinters({ timeoutMs = 15000 } = {}) {
  if (process.platform !== 'win32') return []
  const scriptFile = tempFile('.ps1')
  try {
    fs.writeFileSync(scriptFile, LIST_SCRIPT, 'utf8')
    const { stdout } = await execFileAsync(
      powershellPath(),
      ['-NonInteractive', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', scriptFile],
      { timeout: timeoutMs, windowsHide: true, maxBuffer: 4 * 1024 * 1024 }
    )
    const text = String(stdout || '').trim()
    if (!text) return []
    const parsed = JSON.parse(text)
    const list = Array.isArray(parsed) ? parsed : [parsed]
    return list.map((p) => ({
      name: p.name,
      driver: p.driver || '',
      port: p.port || '',
      isDefault: !!p.isDefault,
      status: p.status ?? null,
      workOffline: !!p.workOffline,
      shared: !!p.shared
    }))
  } catch (err) {
    throw printError('读取系统打印机列表失败，请确认 Print Spooler 服务已启动', err?.message)
  } finally {
    try {
      fs.unlinkSync(scriptFile)
    } catch {
      /* ignore */
    }
  }
}

export { RAW_SCRIPT, LIST_SCRIPT }

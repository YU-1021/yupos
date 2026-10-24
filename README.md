# yupos — 大排档餐饮收银系统

完全本地运行的 Windows 桌面收银系统。Electron + Vue3 + SQLite + Node.js，
**不依赖公网服务器、无公网回调**，所有订单与菜单数据存本机 SQLite。

当前进度：**主程序框架（P1–P3）已落地并验证**。菜单、订单、打印机、收款、
操作员、设置各域的 IPC 与数据层已完整可用；顾客小票/厨房分单的实体排版
（P4）与付款码 3s×45s 自动轮询（P5）为下一阶段，接口签名已冻结。

---

## 快速开始

```bash
npm install          # 首次安装（会自动下载 Electron 二进制）
npm run dev          # 开发模式：Vite HMR + Electron
npm run build        # 构建三端产物到 out/
npm start            # 以构建产物启动（预览）
```

首次运行会创建默认操作员 **收银员 / 口令 1234**（日志中会提示），请登录后修改。

## 验收与自检

本项目自带三层可重复验证，交付前建议全跑一遍：

```bash
npm run smoke        # 纯 Node：迁移/菜单/打印排版/签名/建单/收款编排，70 项
npm run selftest     # 真实 Electron：走 IPC 通道打通全链路，39 项
npm run guicheck     # 真实窗口：Vue 挂载 / 预加载桥 / 无渲染报错
npm run probe        # 运行时探针：Electron 内置 Node 与 node:sqlite 可用性
```

后两者使用独立数据目录（`.selftest/`、`.guitest/`），不会污染现场数据。

## 关键工程决策

### 1. 用 Node 内置 `node:sqlite`，不做原生编译

实测环境：Electron **45.0.0** 内置 **Node 24.22.0**、**SQLite 3.53.4**，WAL 模式可用。

因此本项目**不使用** `sqlite3` / `better-sqlite3`，也**不需要** `electron-rebuild`：
避开了参考工程（`example/xiyin-…`）在 Node 24 下 `npm run rebuild` 频繁失败的坑。
数据库封装（`src/main/db/db.js`）若未来需要降级更换驱动，只需改这一个文件。

### 2. 打印用自建 ESC/POS + Windows RAW，不依赖打印机 SDK

`src/main/print/escpos.js` 自行生成指令字节，`raw.windows.js` 通过 PowerShell
内联 C# 调用 `winspool.drv` 的 `WritePrinter` 以 RAW 类型投递。
好处：无原生模块、无厂商 SDK DLL，兼容 Windows 7 SP1+。
中文按 **GB18030** 编码（`iconv-lite`），58mm=32 列 / 80mm=48 列自适应。

### 3. 微信支付走自研 v2 客户端，不引入第三方 SDK

`src/main/pay/` 内实现 v2 报文（XML）、签名（MD5 / HMAC-SHA256，已用官方
示例值做单元校验）、以及 4 个接口：`micropay` / `unifiedorder` / `orderquery` /
`secapi/pay/reverse`。零依赖、零供应链风险，逻辑完全可控可审计。

### 4. 本地模拟模式（`pay.wxpay.mock`）

没有真实商户号时，在「系统设置 → 微信支付」打开**本地模拟**即可把两条链路跑通：

| 付款码尾号 | 行为 |
|---|---|
| 0 / 6 | 直接支付成功 |
| 1 / 2 | 首次 `USERPAYING`，查询第 2 次后成功 |
| 3 | 余额不足（明确失败） |
| 4 | 一直 `USERPAYING`（用于验证 45 秒超时与撤销分支） |
| 5 | `SYSTEMERROR`（验证"立即查询"分支） |

静态码（NATIVE）出码后，第 2 次查询会自动转为已支付，便于验证"轮询提示 → 人工确认"。

## 目录结构

```
yupos/
├─ shared/                 # 主进程与渲染进程共用（纯 ESM）
│  ├─ ipc-contract.mjs     #   通道常量、事件、订单/支付状态字典
│  ├─ channels.mjs         #   通道白名单（preload 校验用）
│  └─ config.mjs           #   默认配置、轮询参数、深合并
├─ config/app.config.json  # 现场可改的配置（用户级模板写入 userData）
├─ cert/                   # 商户 API 证书（撤销/退款用，严禁入库）
├─ scripts/                # smoke / selftest / guicheck / probe / 别名加载钩子
└─ src/
   ├─ main/                # 主进程：数据库、打印、支付、IPC、会话
   │  ├─ index.js          #   入口：正常 / selftest / guicheck 三种形态
   │  ├─ app-context.js    #   IoC 容器（db/store/repos/services/config/logger）
   │  ├─ windows.js        #   窗口 + 托盘 + 窗口状态持久化
   │  ├─ selftest.js       #   端到端自检（走真实 IPC）
   │  ├─ gui-check.js      #   界面自检
   │  ├─ resolve.js        #   dev/打包 路径解析
   │  ├─ db/               #   连接、PRAGMA、迁移、表元数据、通用仓储、领域查询
   │  ├─ ipc/              #   注册表 + 8 个域 handler
   │  ├─ pay/              #   xml / sign / http / client / mock / 编排服务
   │  ├─ print/            #   escpos / raw.windows / encoding / 打印服务
   │  └─ util/             #   logger / money / time / ids / password / errors / netinfo
   ├─ preload/index.js     # contextBridge 白名单桥（CJS 产物）
   └─ renderer/            # Vue3 + Router + Pinia
      └─ src/pages/        #   Dashboard / Cashier / PayPage / Orders / MenuAdmin / Printers / Settings
```

## 数据与安全约定

- 金额一律 **INTEGER 分**存储，对齐微信 `total_fee`，避免浮点误差。
- 时间一律 **TEXT 本地时间** `YYYY-MM-DD HH:mm:ss`，便于按日期区间索引查询。
- 订单明细保存菜品/分类**名称快照**，菜品改名或删除后历史小票不失真。
- 付款码**只存后四位**；操作员口令用 **scrypt + 随机盐**，不存明文。
- 微信 APIv2 密钥**只写不读**，回显统一替换为 `hasApiKey` 布尔标记。
- 微信请求/响应**全量留痕**（`pay_log`），是 45 秒超时争议与对账的唯一证据。

## 下一阶段（P4 / P5）

- **P4 小票与厨房分单**：`print.service.printReceipt()` / `printKitchenTickets()`
  目前明确抛 `NOT_IMPLEMENTED`。将接入顾客小票排版、按打印机分单聚合、
  `printed_qty` 增量打印（加菜只打新增部分）、打印结果落 `print_log` 并推送前端。
- **P5 付款码轮询**：`pay.service._startMicropayPolling()` 目前仅占位。
  将按需求实现 **3 秒间隔、最长 45 秒**主动轮询，超时后按配置撤销
  （需证书，缺证书时降级为人工核对），进度通过 `event:pay:progress` 推送。

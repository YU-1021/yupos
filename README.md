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

### 打包安装包

```bash
npm run pack:dir     # 只出 unpacked 目录（快速验证，约 1 分钟）
npm run pack:win     # 出 NSIS 安装包 release/<version>/大排档收银-<version>-setup.exe
```

若所在网络访问 GitHub Releases 超时，可先设置镜像再打包：

```powershell
$env:ELECTRON_MIRROR = 'https://registry.npmmirror.com/-/binary/electron/'
```

**打包必须先把应用退出**：若上一次运行的 `win-unpacked\大排档收银.exe` 还在
后台驻留（常驻托盘），electron-builder 会因文件占用报
`EPERM: operation not permitted, unlink ...d3dcompiler_47.dll`。
先结束进程再打包：

```powershell
Get-Process | Where-Object { $_.Path -like '*yupos*' } | Stop-Process -Force
```

## 验收与自检

本项目自带可重复验证，**开发态与打包态都跑**，交付前建议全跑一遍：

```bash
npm run smoke               # 纯 Node：迁移/菜单/明细变更留痕/工单规划/打印排版/收款编排（143 项）
npm run selftest            # 真实 Electron：走 IPC 打通全链路（83 项）
npm run guicheck            # 真实窗口：8 个页面逐页渲染 + 关键元素与按钮收敛断言 + 0 报错

npm run selftest:packaged   # 同上，但运行 release 下的真实打包产物（验证 asar 内路径解析）
npm run guicheck:packaged   # 同上，打包态界面
npm run probe               # 运行时探针：Electron 内置 Node 与 node:sqlite 可用性
```

`guicheck` 会自动登录默认操作员、经 IPC 造出带"加菜 + 退菜 + 已出单"的订单，
再逐页断言**关键元素与交互约束**：

- 点单页：选菜区 + 明细清单 + 桌号快选
- 订单详情页：明细有行、已退折叠区、工单折叠区、出现「出单到厨房」，
  且**旧的平铺打印按钮必须已消失、操作区按钮数 ≤5**（这正是这次重构要锁住的行为）
- 收银页：收款方式页签 + 静态码区 + 明细清单

自检使用独立数据目录（`.selftest*/`、`.guitest*/`），不会污染现场数据。

其中「可定位配置/图标/预加载/渲染页面」四项专门用于拦住打包后资源定位失败的坑：
`extraResources` 落在 `<install>/resources/`，与 asar 内路径不同，早期版本曾因此
导致**门店配置与托盘图标在打包后静默失效**。`src/main/resolve.js` 会同时探测
`process.resourcesPath` 与 asar 内部两套路径。

## 数据存在哪里

所有业务数据（订单、菜品、支付流水、设置）都在一个 SQLite 文件里：

```
%APPDATA%\yupos\data\yupos.db
```

展开后即 `C:\Users\<用户名>\AppData\Roaming\yupos\data\yupos.db`。
**开发态与安装版共用同一个目录**——打包时 asar 内的 `package.json` 只有 `name`
（`yupos`）、没有 `productName`，因此 Electron 的 `userData` 稳定为 `%APPDATA%\yupos`，
不会出现"装完之后找不到数据"的情况。

同一目录下的其他内容：

| 路径 | 内容 |
|---|---|
| `data\yupos.db`（+ `-wal`、`-shm`） | 业务数据库。WAL 模式下**这三个文件要一起备份** |
| `app.config.json` | 现场配置模板（首次运行生成，可编辑） |
| `logs\main-YYYY-MM-DD.log` | 运行日志，按天滚动，保留 30 天 |

遍历与备份：

- 程序**托盘右键 → 打开数据目录 / 打开日志目录**，可直接跳到上述位置；
- 备份时先退出程序（或至少确认 `-wal` 已合并），再整目录复制 `data\`；
- 想换一台机器使用：把整个 `data\` 目录拷过去即可，无需改配置。

> 开发/验收脚本另用独立目录，不碰真实数据：
> `.selftest\`、`.guitest\`（开发态）与 `.selftest-packaged\`、`.guitest-packaged\`（打包态），
> 均在项目根目录下。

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

### 5. 退出流程用控制流哨兵

踩过的坑：**Electron 会把 `process.exit` 改写成延迟退出**
（`e => { process.exitCode = e; app.exit(...) }`），它不会立即终止调用栈。
自检/界面检查里调用它之后，代码会继续往下走到"创建窗口"，
而数据库已在清理阶段关闭 —— 于是刷出一片误导性的"数据库查询失败 / 启动失败"。

因此 `src/main/index.js` 用 `exitNow()` 先清理、再 `process.exit()`、最后抛一个
`EXIT_SENTINEL` 中断 bootstrap，外层 catch 识别哨兵后静默返回。
清理函数 `teardown()` 幂等，并会摘掉 `activate` 等会重建窗口的监听器。

## 业务流程：点单与收银是两个模块

刻意把「把单开对」与「把钱收对」拆开，避免一个界面同时承担下单与收款。
界面上是**三个页面**，各有明确的一句话职责：

| 路由 | 一句话职责 | 能做什么 |
|---|---|---|
| `#/order` | 把菜选对、把单开对 | 选菜（分类/搜索/扫码枪 F2）、临时菜品（F3）、桌号人数备注、确认开单；带 `orderId` 时进入加菜模式 |
| `#/order/:id` | 把这张单管到位 | 加菜、退菜、撤销退菜、改桌号备注、**出单到厨房**、补打、作废、去收银 |
| `#/cashier` | 把钱收对 | 待收款列表（桌号筛选）、两种收款模式、现金收款、核对到账人工确认、打小票；另有「新单收款」打包带走一步到位 |

### 明细：只有一张清单

早期版本按「原行 / 加菜 / 退菜」分三个区块展示，等于把数据库结构直接搬给收银员看，
实际使用中反馈"看着乱"。现在：

- **所有有效菜品在一张清单里**，加菜带 `加` 标签，临时菜品带 `临时` 标签；
- **退菜折进原行**：数量显示 `2 → 1`，整行退掉则变灰划掉；
- **已退记录默认折叠**成一行「已退 N 项 ▸」，需要查/撤销时才展开；
- 厨房出单状态不靠颜色表达，只在单头显示「N 项未出单」/「厨房已出单」。

清单由 `CartPanel` 一个组件渲染，点单页、订单详情页、收银页共用同一份外观与金额算法。

### 按钮：按状态收敛

早期版本平铺 8 个按钮（保存加菜 / 打加菜单 / 打退菜单 / 送未出过的单 / 作废 / 去收银 / 退菜 / 撤销退菜），
收银员不知道当前该点哪个。现在**操作区最多 4 个按钮**，随状态变化：

| 状态 | 主操作 | 次操作 | 收进「更多 ▾」 |
|---|---|---|---|
| 有未保存的加菜 | 保存加菜（N） | ＋加菜 / 去收银 | 重新出未出过的单 / 打顾客小票 / 作废整单 |
| 待支付·有未出单内容 | **出单到厨房（N）** | ＋加菜 / 去收银 | 同上 |
| 待支付·全部已出单 | 去收银 → | ＋加菜 / 更多 | 打顾客小票 / 作废整单 |
| 已收款 | 打顾客小票 | 补打未出的单 | — |

关键取舍：**加菜单/退菜单在系统内部仍是两张单（厨房抬头不变），但界面上合并成一个
「出单到厨房」**——收银员不需要区分加还是退，只要知道"有变更要送厨房"。

桌号按需求只收**纯数字**（1~4 位），留空表示打包带走。
原因：桌号要参与排序与按桌筛选，自由文本会让「12 号桌」排到「2 号桌」前面。

### 明细变更：加菜与退菜都是"追加式留痕"

开单后**不修改、不删除**原始明细行，而是追加变更行（对应 `migration 002`）：

| 行类型 | 何时写入 | 有效数量 | 用途 |
|---|---|---|---|
| `NORMAL` 原始行 | 开单时 | `qty - 已退份数` | 首单送厨房 |
| `ADD` 加菜行 | 每次加菜追加一行 | `change_qty` | 单独出一张**加菜单** |
| `VOID` 退菜行 | 每次退菜追加一行 | 恒为 0 | 单独出一张**退菜单** |

为什么不直接删行：厨房可能已经按原单出过菜，物理删除会让"退了什么、退了几份、谁退的"
彻底丢失，也没法通知厨房停做。

金额一律按**有效数量**重算（退菜不计、加菜计入），挂单列表与收款页看到的金额
始终与实际应收一致。退菜支持**部分退**（如 3 份退 1 份），并记录操作员与原因；
误操作可**撤销退菜**恢复数量。

### 临时自定义菜品

菜单里没有的菜（如"老板特调""临时加料"）可在点单页左上角直接手输**名称 + 金额 + 数量**：

- 排在整个订单**第一位**（界面上也置顶，方便一眼看到）；
- 计入应收金额；
- **不进厨房分单**（菜单上没有的菜，让厨房口头确认比打单更可靠）。

### 小票：厨房分单 vs 顾客整合版

| 单据 | 内容 |
|---|---|
| 厨房小票（可多张） | 按打印机分单，**不含任何价格**；首单 / 加菜单 / 退菜单各自独立抬头，退菜数量带 `-` 前缀并提示"请厨房停做" |
| 顾客小票（一张） | **最终整合版**：只体现有效数量与最终金额，加菜已并入、退菜已扣除，客人看到的就是实际要付的钱 |

### 厨房工单：补打以"工单"为单位

早期实现只用布尔标记"某行是否打印过"，导致补打逻辑是错的：
`mode:'all'` 会把**所有已打过的单再全打一遍**（厨房收到重复单），
补打本身又会回写归属、把已打的行再标一遍，账目被搅乱。

现在每生成一张厨房单就落一行工单记录（`print_ticket`，迁移 003），
含**菜品快照与文本快照**，于是：

- **出厨房单**只出"还没出过工单"的内容，重复点不会重复出纸；
- **补打**是"重新投递某一张工单"，内容取自快照（哪怕菜品后来改价，补打内容与当初一致），
  并且**完全不改动任何业务数据**；
- 打失败的工单会留在订单页的工单列表里标记 `未打出`，顶部显示红点提醒，点一下即可补打；
- 补打、出单、退菜各自记 `print_log`，现场可查"到底打没打、谁点的"。

两个字段的语义刻意分开，这是避免漏打与重复打的关键：

| 字段 | 何时置位 | 含义 |
|---|---|---|
| `printed_ticket_id` / `printed_qty` | **派发工单时**（哪怕投递失败） | 这批内容已出过单，不再自动重出 |
| `change_printed` | **仅投递成功时** | 这道菜确实送到厨房了 |

若混为一谈，就会出现两种事故：失败也标"已送" → 厨房永远收不到；
失败不标 → 每点一次按钮就往外蹦一张重复单。补打是唯一的"重出"通道。

同一次操作里的多个菜会**合并成一张单**（按 `changed_at` 批次），
不会出现"加了三个菜蹦三张纸"。

## 目录结构

```
yupos/
├─ shared/                 # 主进程与渲染进程共用（纯 ESM）
│  ├─ ipc-contract.mjs     #   通道常量、事件、订单/支付状态字典
│  ├─ channels.mjs         #   通道白名单（preload 校验用）
│  └─ config.mjs           #   默认配置、轮询参数、深合并
├─ config/app.config.json  # 现场可改的配置（用户级模板写入 userData）
├─ cert/                   # 商户 API 证书（撤销/退款用，严禁入库）
├─ scripts/                # smoke / selftest / guicheck / probe / db-info / 别名加载钩子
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
   │  │  └─ templates/     #     receipt（顾客整合版）/ kitchen（厨房分单）
   │  └─ util/             #   logger / money / time / ids / password / errors / netinfo
   │                       #   order-items（有效数量与变更留痕计算）/ order-input（桌号规则）
   ├─ preload/index.js     # contextBridge 白名单桥（CJS 产物）
   └─ renderer/            # Vue3 + Router + Pinia
      ├─ components/order/ #   MenuBrowser 选菜 / CartPanel 明细清单 / OrderDetailPanel 订单详情
      │                    #   KitchenTicketsPanel 工单补打 / OpenOrderList 挂单列表
      ├─ composables/      #   useKitchen（出单与补打的共用逻辑）
      ├─ utils/            #   printWindow（打印承载窗口）
      └─ src/pages/        #   Dashboard / OrderPage / OrderDetailPage / CashierPage
                           #   Orders / MenuAdmin / Printers / Settings
```

## 数据与安全约定

- 金额一律 **INTEGER 分**存储，对齐微信 `total_fee`，避免浮点误差。
- 时间一律 **TEXT 本地时间** `YYYY-MM-DD HH:mm:ss`，便于按日期区间索引查询。
- 订单明细保存菜品/分类**名称快照**，菜品改名或删除后历史小票不失真。
- 付款码**只存后四位**；操作员口令用 **scrypt + 随机盐**，不存明文。
- 微信 APIv2 密钥**只写不读**，回显统一替换为 `hasApiKey` 布尔标记。
- 微信请求/响应**全量留痕**（`pay_log`），是 45 秒超时争议与对账的唯一证据。
- 改单类操作（加菜/退菜/改桌号/改备注/作废）一律**只允许作用于待支付订单**；
  已收款订单必须走退款/撤销，避免"账已收、单还在改"。
- 明细**只追加不删除**：退菜留痕并记录操作员与原因，可撤销；
  退掉已出厨房单的菜时会在日志留痕提示需通知厨房停做。
- 厨房工单**只追加**：出单与补打都不改动已生成的工单，
  "已派发"与"已打出"分成两个字段记录（见上文厨房工单章节）。

## 下一阶段

- **P5 付款码轮询**：`pay.service._startMicropayPolling()` 目前仅占位。
  将按需求实现 **3 秒间隔、最长 45 秒**主动轮询，超时后按配置撤销
  （需证书，缺证书时降级为人工核对），进度通过 `event:pay:progress` 推送。
  收银页已在监听该事件，接入后进度条会自动变为真实轮询状态。

- **现金找零与钱箱**：已在打印层实现 `openCashDrawer`（ESC p），
  可在现金收款时联动弹开钱箱。

- **打印模板微调**：当前小票/厨房单排版已可用，后续可按门店习惯调整字号、
  是否打印条码、是否打印操作员等（配置项已预留：`receipt.title` / `receipt.footer` /
  `kitchen.printRemark` 等）。

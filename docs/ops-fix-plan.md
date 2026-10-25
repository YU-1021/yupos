# 生产就绪临时计划（运维视角）

> 这份文档是**待办清单**，不是设计说明。每条都写清：现象 → 影响 → 怎么改 → 怎么验证。
> 顺序按"什么时候会咬你"排，不按技术难度排。
> 状态：`[ ]` 未开始 / `[~]` 进行中 / `[x]` 已完成

---

## 已经解决（本轮）

### [x] P0-1 付款码轮询空壳 → 收钱链路闭环

**现象**：`_startMicropayPolling()` 只打一行 `logger.warn('尚未实现')` 就返回。
顾客扫码、输密码、微信真的扣了款，系统却停在 `WAITING`——**钱收了，单没结**。

**改动**：
- 实现 3 秒 × 45 秒主动查询（`orderquery`），单步逻辑抽成 `pollMicropayOnce()`
- 成功 → 落单已支付 + 流水 `SUCCESS` + 推 `payProgress` 事件
- `PAYERROR`/`CLOSED`/`REVOKED` → 流水失败 + 界面显示原因
- 超时 → 等够 15 秒（微信要求）→ `/secapi/pay/reverse` 撤销
- 超时且无证书 → 流水 `TIMEOUT` + 提示"到商户后台核对"，**不会假装成功**
- 网络异常 → 不算失败，保持等待交给下一轮
- 轮询器按 `transactionId` 登记，可被 `stopMicropayPolling()` 掐掉，防"幽灵轮询把已作废的单结掉"
- 定时器 `unref()`，不阻止进程退出

**验证**：selftest 5 条（轮询起点/参数/第2次成功/自动落单/超时撤销）+ smoke 8 条
（含幂等、可停止、超时分支）。日志实测：
`付款码支付超时（流水 #2）：已撤销`。

### [x] 移除「顾客扫店内静态码 + 人工确认」收款方式

**理由**：顾客自己输金额会输错；到账全靠人肉核对。收银员扫码时金额由系统算出。

**改动**：删除 `createStaticCode` / `confirmManual` / `unifiedorder` /
`PAY_CONFIRM_MANUAL` 通道 / 收银页静态码页签与二维码区 / `pay.defaultMode` /
`pay.enableQrPolling` / `qrcode` 依赖；`confirmed_by` 不再写入（历史单据仍可读）。

### [x] 测试时间依赖：smoke 硬编码日期

**现象**：用例里写死 `2026-10-24`，跨过零点后按日期查询的断言全挂。
**改动**：改为 `TODAY` / `TODAY_COMPACT` / `TOMORROW_COMPACT` 动态推导。
**验证**：smoke 239 项全通（在 10-25 这天跑）。

---

## P0 — 上线前必须有

### [ ] P0-2 迁移前自动快照

**现象**：`migrate.js` 直接跑 DDL，没有备份动作。目前已有 6 个迁移，全部在启动时自动执行。
**影响**：一次失败的迁移 = 结构半新半旧、无法回退。而升级恰好最需要"倒退键"。
**做法**：
1. 检测到 `待执行迁移数 > 0` 时，先把 `yupos.db` + `-wal` + `-shm` 复制到
   `<输出目录>/yupos-升级快照-<版本>-<时间>/`（复用现有 `backupDatabase`）
2. 快照失败**不阻断**启动，但要在日志与自检面板里明确告警
3. 迁移成功后写一行 `migration_ok` 日志，便于事后核对
**验证**：smoke 断言"有迁移时生成快照目录，且快照文件数与源文件一致"；
selftest 断言"全新库首启也会快照"。

### [ ] P0-3 每日自动备份（保留 7 份）

**现象**：备份功能存在且正确（含 WAL 三件套），但**只能手动点**。
**影响**：断电、坏盘、误删 = 全部经营数据消失，且没有第二份。
**做法**：
1. 启动时 + 每 6 小时检查一次"今天有没有备份过"，没有就备一份
2. 目录命名 `yupos-数据备份-YYYYMMDD`，只保留最近 7 份，超出按时间删旧的
3. 备份失败写日志 + 自检面板红点（不要静默）
4. 设置项 `backup.enabled`（默认 true）与 `backup.keepDays`（默认 7）
**验证**：smoke 用假目录伪造 8 个历史备份 → 断言清理后只剩 7 个且删的是最旧的；
selftest 断言"启动后产生了今天的备份"。

---

## P1 — 营业高峰期会放大

### [ ] P1-4 打印不再每次启动 PowerShell + 编译 C#

**现象**：每次打印都 `execFile(powershell.exe)` 并 `Add-Type` 编译内联 C#。
**实测**：PowerShell 空启动 **736ms**、`Add-Type` 编译 **1295ms**。一张小票 ≈ 1.5–2 秒，
多台厨房机连打更久，且每次都是一次进程创建 + 编译，CPU 尖峰明显。
**做法**（按性价比排序）：
1. **首选**：把 `winspool.drv` 调用编成一个小 EXE（`PrintRaw.exe`），首次启动时用
   `csc`（.NET Framework 自带）编译到 `<userData>/bin/`，之后 `execFile` 直接传参
2. 备选：常驻一个 PowerShell 会话，用 stdin 喂任务（复杂度更高，且要处理会话死掉重建）
3. 无论哪种，都要保留现在的超时（20s）与失败回退系统打印
**验证**：smoke 断言"第二次打印的耗时 < 第一次的 50%"（冷/热对比）；
打印结果与现有 `.bin` 逐字节一致（用 print:demo 的样例对比）。

### [ ] P1-5 打印队列 + 自动重试

**现象**：无队列、无重试。打印机离线/卡纸 = 一次性失败，靠人看到红点再点补打。
**影响**：营业高峰没人盯着屏幕，漏单就是客人等菜。
**做法**：
1. 打印任务落 `print_queue` 表（payload 引用 `print_ticket.id`，不存字节）
2. 失败任务退避重试（5s / 15s / 60s，最多 3 次），成功即删
3. 界面显示"待重试 N 张"，可手动立即重试 / 取消
4. 进程重启后未完成任务继续跑（表持久化，天然支持）
**验证**：smoke 模拟前两次 `printRaw` 抛错 → 断言第 3 次成功、队列清空；
selftest 断言"打印失败后任务入队，恢复后自动补打"。

### [ ] P1-6 开机自启 + 崩溃自愈

**现象**：`setLoginItemSettings` / `app.relaunch` / `child-process-gone` 全无。
**影响**：收银机断电重启后要人手动双击；渲染进程崩了只有白屏。
**做法**：
1. 设置项 `app.autoStart`（默认开），调用 `app.setLoginItemSettings({ openAtLogin })`
2. 监听 `render-process-gone` / `child-process-gone` → 记录日志 → `win.reload()`
   （连续崩溃 3 次则停下来弹窗，避免无限重启风暴）
3. `uncaughtException` 里若判定为可恢复，给一次 `app.relaunch()` 机会
**验证**：selftest 里用 `webContents.forcefullyCrashRenderer()` 触发崩溃，
断言主进程自动 reload 且界面恢复可用。

### [ ] P1-7 明确"单机"边界，并把决策写下来

**现象**：一个 SQLite 文件、一个 Electron 进程，只能单机。
`requestSingleInstanceLock` 只保护同一台机器，跨机器没有保护。
**影响**：大排档常见"点单平板 + 收银台式机"，加第二台会写坏数据库。
**做法**（二选一，先做决定再写代码）：
- **方案 A（推荐先做）**：接受单机。在 README 与设置页明确写"仅支持单机使用，
  多台同时写会损坏数据"，并加一条启动检查（检测数据目录是否在共享盘/网络路径，是则拒绝启动）
- **方案 B**：局域网服务端（SQLite 换 Postgres 或加一层 owner 进程），
  客户端只走 IPC/HTTP。工作量大，属第二阶段
**验证**：方案 A 断言"数据目录在网络路径时启动被拒绝并给出明确提示"。

---

## P2 — 半年后开始疼

### [ ] P2-8 `pay_log` 保留策略

**现象**：存完整 `request_xml` + `response_xml`，无清理。
**估算**：轮询上线后每笔 1 + ~15 = 16 行 × ~3.5KB ≈ 56KB/笔；
100 单/天 ≈ **5.6MB/天 ≈ 2GB/年**。备份、诊断导出都会跟着变慢。
**做法**：
1. 保留策略：90 天内全量，90 天以上只保留"摘要行"（api / ok / err_code / cost_ms /
   金额 / 单号），`request_xml` 与 `response_xml` 置空
2. 每日一次清理，单次最多删 N 行，避免长事务卡住前台
3. 清理后再择机 `PRAGMA wal_checkpoint(TRUNCATE)`，必要时 `VACUUM`
**验证**：smoke 造 120 天前的日志 → 断言全量字段被置空但行还在（可查）；
断言 90 天内的行**完全不动**。

### [ ] P2-9 密钥与私钥加密（DPAPI）

**现象**：`app.config.json` 里 `apiKey` 明文，`cert/apiclient_key.pem` 明文私钥。
**影响**：任何能读 `%APPDATA%` 的进程都能拿走商户私钥。
**做法**：
1. 新增 `src/main/util/secret.js`：用 `CryptProtectData`/`CryptUnprotectData`（DPAPI）
   加解密，密文以 `enc:v1:` 前缀存进配置
2. 读取时透明解密；写入时自动加密；迁移时把已有明文就地加密
3. 私钥文件同样处理（或至少用 `icacls` 收紧到当前用户）
4. 配置导出/诊断时**永不输出**密钥
**验证**：smoke 断言"写入后配置文件里没有明文 apiKey"、"读回来等于原值"、
"诊断导出内容不含密钥"。

### [ ] P2-10 退款 + 对账

**现象**：只有 `reverse`（超时冲正），没有 `refund`；没有 `downloadbill`。
**影响**：餐饮退款是高频操作（退菜、重称、结错账）；对账全靠人看微信后台。
**做法**：
1. `/secapi/pay/refund`：订单明细加"退款"动作，记录退款单号、金额、操作员、原因
2. `/pay/downloadbill`：按日拉账单，与本地 `pay_transaction` 逐笔比对，输出差异报告
3. 差异报告落到统一输出目录，自检面板可一键打开
**验证**：mock 实现 refund/downloadbill；smoke 断言"部分退款后订单金额与流水一致"、
"账单比对能发现人为篡改的差异"。

### [ ] P2-11 生产包剔除自检工具

**现象**：`app.asar` 含 `selftest.js` / `gui-check.js` / `YUPOS_SELFTEST` / `YUPOS_GUI_CHECK`。
**影响**：发布了带"批量造订单 + 切模式"能力的二进制。
**做法**：electron-vite 构建时用 `define` 或独立入口，把这两个模块在 `prod` 构建里
`import.meta.env` 条件剔除；或 `electron-builder` 的 `files` 排除。
**验证**：打包后 `grep` asar 断言不含这两个文件名与两个环境变量名。

### [ ] P2-12 CI + 发布流程

**现象**：三件套（smoke/selftest/guicheck）质量不错，但**全靠手工跑**，无 CI。
**做法**：
1. GitHub Actions：push / PR 跑 `npm run smoke`（纯 Node，可直接在 Linux runner 跑）
2. Windows runner 跑 `selftest` + `guicheck`（需要真实 Electron 窗口）
3. 打 tag 触发 `pack:win`，产物上传为 artifact
**验证**：PR 上能看到三件套状态；故意提交一个坏断言，确认 CI 变红。

### [ ] P2-13 日志体积上限

**现象**：按天切分、保留 30 天，但**单日文件无大小上限**。
异常刷屏（比如打印机一直失败）时单日可到几百 MB。
**做法**：单文件超过 20MB 就滚动成 `.1` `.2`，最多 3 个。
**验证**：smoke 写入超量日志 → 断言产生滚动文件且总量受限。

---

## 架构层面的三个结构性问题

这三条不急，但每改一处功能都在为它们付利息。

### [ ] A-1 业务规则散在 IPC 层

`editableOrder()`、"只能改待支付单"这类规则写在 `order.ipc.js` 里，
`repositories` 直接返回 SQL 行。换个入口（将来的平板端 / HTTP）就绕过规则。
**做法**：抽出 `src/main/domain/order.js`，规则与状态迁移收在这里，IPC 只做参数校验与转发。

### [ ] A-2 订单状态是裸字符串

`status === 'PAID'` 散落在 11 个文件，没有状态机。
加一个状态要改十几处，且容易漏掉某处判断。
**做法**：`ORDER_TRANSITIONS` 表定义合法迁移，`assertTransition(from, to)` 统一校验；
散落的比较逐步替换。

### [ ] A-3 `print.service.js` 636 行身兼四职

模板拼装 + RAW 投递 + 打印日志 + 工单追踪在一个文件里，改任何一件都有回归风险。
**做法**：拆 `print/templates/*`（已有）、`print/delivery.js`（投递与重试）、
`print/tracking.js`（工单与打印日志），`print.service.js` 只做编排。

---

## 验收基线

每次改动后必须全绿才算完成（命令见 README「验证」一节）：

| 命令 | 当前基线 |
|---|---|
| `npm run smoke` | 239 项 |
| `npm run selftest` | 137 项 |
| `npm run guicheck` | 8 页 + 布局体检 |
| `npm run selftest:packaged` | 137 项 |
| `npm run guicheck:packaged` | 8 页 |

另外两条硬规矩：

1. **测试不许写真实桌面**：一律通过 `YUPOS_DESKTOP` 重定向到临时目录；
2. **测试不许依赖当天日期**：所有日期从 `TODAY` / `TOMORROW_COMPACT` 推导。

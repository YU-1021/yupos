# 数据库结构

> 结构版本：**v5**（`PRAGMA user_version`）
> 基准快照：`dotnet/tests/fixtures/expected-schema.txt`
> 定义位置：`dotnet/src/YuPos.Data/Sqlite/Migrations.cs`

---

## v5 迁移（2026-11-15）：优惠显式化为 `discount_cent`

**起因**：优惠一直只是"实收比应收少多少"这个隐式差值 —— 没有字段、没有原因。
店主月底想知道"这个月让了多少价"只能自己拿应收减实收；
以后一旦有别的减项（抹零、赠菜、平台补贴），这个差值就说不清是谁了。

**做了什么**（重建 `order`）：

| 动作 | 说明 |
|---|---|
| 新增列 | `discount_cent INTEGER NOT NULL DEFAULT 0 CHECK (discount_cent >= 0)` |
| 历史回填 | 只对 `PAID/MAKING/DONE` 取 `MAX(0, total_cent - paid_cent)`；待结与作废记 0 —— 它们 `paid_cent` 本来就是 0，直接相减会把"整单未付"算成"打了全折" |

**口径**（店主 2026-11-15 定稿）：实收必须 ≤ 应收，差额就是让价；实收大于应收 = 找零，拒绝。
写入点在收款路径（`MarkPaid`），读的地方不再自己算。

**另外**：v5 同时落定**营业日 = 凌晨 5 点切日**（`app.bizDayCutHour`，默认 5）。
一个营业日的查询区间是 `[当天 05:00, 次日 04:59:59]`，由 `BizCalendar` 统一给出 ——
单号、支付流水号前缀、订单查询都按它走。

---

## v4 迁移（2026-11-15）：金额与数量"不许为负"写进库

**起因**：`total_cent` / `paid_cent` / `price_cent` / `amount_cent` / `qty` / `change_qty`
这六列原来**一个约束都没有**。任何一处计算 bug、任何一次手工改库，负数金额都会一路进日报与对账 ——
而这种错"看起来都能读，就是不对"，事后极难追。

**做了什么**（重建三张表，SQLite 加不了 CHECK）：

| 表 | 新约束 |
|---|---|
| `order` | `total_cent >= 0`、`paid_cent >= 0`；`pay_method` 的 CHECK 补上历史值 `WX_STATIC_MANUAL` |
| `order_item` | `price_cent >= 0`、`qty >= 0`、`amount_cent >= 0`、`change_qty >= 0` |
| `pay_transaction` | `amount_cent >= 0`；`method` 的 CHECK 补上 `WX_STATIC_MANUAL` |

另外新增一个索引：`ix_item_dish ON order_item(dish_id)`。
v2 摘掉 `dish` 外键之后，连 SQLite 自动建的那条索引也没了 ——
"这道菜卖过多少"（`CountByDish`）每一次都在全表扫。

**为什么补历史值而不是归一化**：`WX_STATIC_MANUAL`（顾客扫店内静态码 + 收银员人工确认）
在域里明确标注"历史值，只用于读"。v3 的 CHECK 不许存它，于是**任何重建 `order` 表的迁移
都会因为一行历史数据整条失败**（本迁移就是）。归一化成 `CASH` 会篡改历史账目的支付方式，那是对账依据。

**安全性**：迁移前有在线一致备份；迁移期间外键关闭（`DROP TABLE "order"` 会触发
`order_item` 的 CASCADE 清空明细，v3 踩过）；外键自检在每个迁移事务内、提交之前跑，
违规就回滚，库停在 v3 仍能开张。

**盲区已补**：`PRAGMA table_info` 看不到 CHECK 约束（它只看列名/类型/默认值）。
所以结构基准现在**同时**记录 `sqlite_master` 里的原始建表语句（`ddl|table|…` 段，空白已压平），
CHECK / DEFAULT / 外键写法一旦变化，基线立刻报红。
反向验证过：删掉 `order_item.qty` 的 `CHECK (qty >= 0)`，
`空库迁移后结构与基准一致` 立刻失败，并直接指出是哪一行 DDL。

**仓储面也收干净了**：v3 删掉的那 7 张配置表不再有仓储
（`Repositories` 只留当前 7 张表）。留着它们的仓储等于给"读同一件事"留两条路，
谁哪天顺手用 `Repositories.Operators` 读一次，就会拿到"表不存在"或迁移前的旧值。
需要读旧表的地方（`MenuFile.FromDatabase` / `AppConfigFile.FromDatabase`）
改为直接收一条 `SqliteConnection`，并只在表真的存在时临时建仓储 —— 那才是它们的真实语义。

---

## v3 迁移（2026-11-15）：数据库只留订单

**起因**：用户定稿「数据库只放订单」。菜单搬进 `menu.json`，桌台/操作员/打印机搬进 `app-config.json`。
留着那 7 张配置表只有一个后果：**两张嘴说同一件事** —— 有人在文件里加了人，库里查不到；
库里的旧行又没人更新。

**做了什么**：

| 动作 | 对象 | 说明 |
|---|---|---|
| 重建 | `order`、`order_item`、`pay_transaction`、`print_log`、`print_ticket` | 去掉指向 `operator` / `printer` 的外键；**列与数据全保留**；13 个索引逐个重建 |
| 删除 | `category_printer`、`dish`、`category`、`dining_table`、`operator`、`printer`、`setting` | 全部已搬进两个配置文件 |

**结果：14 张 → 7 张**：`order` / `order_item` / `pay_transaction` / `pay_log` / `print_log` / `print_ticket` / `order_seq`。

**顺序与开关（踩过的坑）**：

- 必须先重建子表、再删父表 —— `DROP TABLE operator` 会被 5 张子表的外键挡住。
- 更隐蔽的一条：`DROP TABLE "order"` 会当作"删光所有行"，触发 `order_item` 的
  `ON DELETE CASCADE`，**把明细连坐清零**（实测：order_item 直接变 0 行）。
  SQLite 官方的重建流程是 `foreign_keys=OFF` → 改 → `foreign_key_check` → `ON`，
  而 `PRAGMA foreign_keys` 在事务内不生效，所以开关放在 `DatabaseMigrator` 的**事务外**。
- 关过检查就必须自己验一遍：迁移结束立刻跑 `PRAGMA foreign_key_check`，
  有违规就抛错（而不是等几个月后某次查询才莫名其妙少几行）。

**历史可读性**：`order.operator_id`、`order_item.changed_by`、`print_log.printer_name`
都是当时写下的快照值，删掉父表不会让它们变空 —— 只是不再被约束住。

**升级前两道保险**：

1. 库文件旁 `backup/pre-migrate-v3-{时间戳}/yupos.db`（SQLite 在线备份 API，一次拿到一致快照）；
2. 迁移**之前**把库里的菜单/桌台/操作员/打印机导成两个配置文件（`AppServices.ExportLegacyConfigIfNeeded`）——
   先迁移再导出的话，店主的菜单就只剩一份示例数据了，那是丢数据不是升级。

> 老版本的库回退方式只有一个：把上面那份备份拷回去。旧 Node 版早已不再使用，这是**已知且接受**的代价。

---

## 零、v2 迁移（2026-11-15）：`order_item` 解绑 `dish` 外键

**起因**：菜单搬到程序目录的 `menu.json`（用户定稿：数据库只放订单）。
店主在文件里手写一道新菜之后，那行的 id 在 `dish` 表里并不存在 ——
带着 v1 的外键，这道菜**一点就报** `FOREIGN KEY constraint failed`，
可菜单文件本身是合法的。

**做了什么**：`order_item.dish_id` 从"外键引用"降级为"历史引用"。
值仍然保留（"这道菜卖过多少"照样能查），但不再参与完整性约束。

| 项目 | 变化 |
|---|---|
| `order_item.dish_id` | 去掉 `REFERENCES dish(id)`，列与数据都保留 |
| 重建索引 | `ix_item_order` / `ix_item_change_type` / `ix_item_ref` 照旧 |
| 其它外键 | 全部不动（`order_id`、`ref_item_id`、`changed_by`） |

**怎么做的**：SQLite 删不掉已存在的外键，只能重建表（建新表 → 拷数据 → 删旧表 → 改名 → 重建索引）。
迁移开头是 `PRAGMA defer_foreign_keys = ON` —— 迁移在事务里跑，
而 `PRAGMA foreign_keys` 在事务内不生效，只有 `defer_foreign_keys` 能在这个时机把校验推到 COMMIT。

**守门用例**：`OrderItemDishFkMigrationTests`（在 v1 上插一条指向不存在菜品的明细必须失败，
升级后同样一条必须成功，且 `PRAGMA foreign_key_check` 为空）、
`MenuExternalizationTests.只在菜单文件里的菜也能下单`。

> `dish` / `category` / `category_printer` 三张表这一版**仍然在**，但菜单已经不再写入它们。
> 删表与"操作员/打印机外置"一起处理（后续阶段）。

---

## 一、2026-11-01 的结构重整（重要）

### 做了什么

把原先**从旧版 Node 逐字抄来的 6 个迁移**合并成**一份干净基线（v1）**。

| 项目 | 重整前 | 重整后 |
|---|---|---|
| 迁移数量 | 6 个（v1~v6） | **2 个**（v1 基线 + v2 解绑 dish 外键） |
| 累计方式 | 逐次 `ALTER TABLE` 加列 | 列直接写在 `CREATE TABLE` 里 |
| 外键 | `print_ticket` / `print_log` / `pay_log` 没有外键 | 补齐 |
| 索引 | 缺 `order_item.ref_item_id` | 补齐（共 23 个） |
| 枚举列 | 无约束，写错值也存得进去 | 加 `CHECK` 约束 |
| 表数 | 13 | **14**（新增 `dining_table`） |

### 为什么可以这么做

- **尚未进入正式生产**：现场那份库里的 20 条订单是调试数据，已确认可清（原件已备份到 `桌面\yupos-诊断\db-backup-20261101-002911`）。
- **旧版 Node 程序不再使用**：C# 版是唯一方向，不必再迁就旧版的列名与语义。

### 代价与注意

> ⚠️ **旧版 Node 程序不能再读这个库。**
> 而且因为基线版本号变成 v1，现场的 v6 库在版本号上"比程序新"，
> 程序会**明确拒绝打开**并提示重建 —— 这是刻意的，
> 避免在表结构对不上的情况下继续读写。

需要重建时：

```powershell
YuPos.App.exe --reset-db          # 先自动备份到 桌面\yupos-诊断\db-reset-*，再删除
```

改结构后要同步更新基准：

```powershell
cd dotnet
$env:UPDATE_SCHEMA_BASELINE = "1"; dotnet test; Remove-Item Env:\UPDATE_SCHEMA_BASELINE
```

---

## 二、本轮新增的数据类型

### 1. `dining_table`（桌台）— 新增表

支撑"桌台图"与"桌台管理"。

| 列 | 类型 | 说明 |
|---|---|---|
| `id` | INTEGER PK | |
| `name` | TEXT NOT NULL **UNIQUE** | 桌名。**同时就是订单里的 `order.table_no`** |
| `area` | TEXT NOT NULL DEFAULT '大厅' | 区域：大厅 / 房间 / …（可自由扩展，故**不加 CHECK**） |
| `sort_no` | INTEGER NOT NULL DEFAULT 0 | 同区域内展示顺序 |
| `is_enabled` | INTEGER NOT NULL DEFAULT 1 | 停用的桌台不出现在桌台图上 |
| `created_at` / `updated_at` | TEXT | |

索引：`ix_table_area(area, sort_no)`。

**为什么订单关联"桌名"而不是"桌台 id"**：桌名是店主与客人都看得懂的东西，
历史单据、小票、对账都直接显示它；用 id 就得在每处再查一次名字，
而且桌台被删掉后历史单据会失去可读性。
代价是改名后旧单仍显示旧名 —— 这恰恰是我们要的（单据要反映当时的事实）。
因此**刻意不加外键**。

### 2. `order_item.unit`（单位快照）— 新增列

下单时的单位（份 / 斤 / 瓶）。小票上"数量（一斤）"靠它显示。
存快照而不是实时查 `dish.unit`：菜品的单位改了，历史小票不该跟着变。

`dish.unit` 本来就存在，这次给小票用上了。

### 3. 补齐的外键（原先缺失）

| 表 | 列 | 指向 | 为什么重要 |
|---|---|---|---|
| `print_ticket` | `order_id` | `order(id)` | 工单必须挂在真单上，否则补打会指向不存在的单 |
| `print_log` | `order_id` | `order(id)` | 同上 |
| `pay_log` | `transaction_id` | `pay_transaction(id)` | 微信报文留痕必须挂到具体流水，对账才有意义 |
| `order_item` | `changed_by` | `operator(id)` | "谁改的单"必须指向真实操作员（审计要求） |
| `order_item` | `ref_item_id` | `order_item(id)` | 退菜行必须指向被退的那一行 |

> 加了 `changed_by` 外键之后，**测试里原来那个假的 `ChangedBy = 1` 立刻失败了** ——
> 这正是加约束的价值：不合法的数据在写入时就被拦住，而不是等到审计时才发现查不到人。

### 4. 新增的 `CHECK` 约束

取值封闭的枚举列全部加了约束。**让"写错一个状态值"在落库时就被拦住**，
而不是等到报表里出现一个谁也不认识的状态。

| 表.列 | 允许值 |
|---|---|
| `order.status` | PENDING / PAID / MAKING / DONE / CANCELLED |
| `order.pay_method` | NULL / CASH / WX_MICROPAY |
| `order_item.change_type` | NORMAL / ADD / VOID |
| `printer.usage` | receipt / kitchen |
| `printer.cut_mode` | 0 / 1 |
| `pay_transaction.status` | INIT / WAITING / SUCCESS / FAIL / TIMEOUT / REVERSED |
| `pay_transaction.method` | CASH / WX_MICROPAY |
| `print_ticket.ticket_type` | NORMAL / ADD / VOID |
| `print_ticket.print_mode` | AUTO / MANUAL / REPRINT |
| `print_ticket.status` | PENDING / SUCCESS / FAIL（打印队列已改内存，`VOIDED` 不再需要） |
| `print_log.job_type` | receipt / kitchen / slip |
| `print_log.status` | SUCCESS / FAIL |
| `operator.role` | cashier / manager |
| 各布尔列 | 0 / 1 |

**这些约束都有测试验证真的在拦**（`SchemaBaselineTests.枚举列的非法取值必须被拒绝`）——
加了约束却没人验证，等于没加。

### 5. 顺带修掉的并发缺陷

`ColumnConvention.MappableProperties` 的反射缓存原本是普通 `Dictionary`，
多线程首次访问同一类型时会抛"集合状态已损坏"。
应用里会有后台线程（支付轮询、打印队列）与界面线程同时用仓储，
所以这是个真实隐患，已改为 `ConcurrentDictionary`。
（是并行跑测试时暴露出来的。）

---

## 三、全部 14 张表

| 表 | 作用 | 关键点 |
|---|---|---|
| `category` | 菜品分类 | `name` 唯一；出菜单按 `sort_no` 分组 |
| `printer` | 打印机 | 区分 `receipt`（小票 58mm）/ `kitchen`（厨房 80mm）；`paper_cols` 32/48 |
| `dish` | 菜品 | `unit` 支持按斤卖；`print_kitchen` 控制是否上厨房单；同分类内菜名唯一 |
| `category_printer` | 分类→出品口 | 一个分类可映射多台，实现一菜多打 |
| `operator` | 操作员 | 口令 scrypt 哈希；空表示免口令 |
| **`dining_table`** | **桌台** | **本轮新增**；分区域；桌名即订单的 `table_no` |
| `order` | 订单 | `created_at`=开台时间、`paid_at`=结单时间；`order` 是保留字，SQL 必须加引号 |
| `order_item` | 订单明细 | **追加式留痕**：NORMAL 原始 / ADD 加菜 / VOID 退菜；不改写历史行 |
| `pay_transaction` | 支付流水 | `pay_no` 唯一；付款码只存后 4 位 |
| `pay_log` | 微信报文留痕 | 45 秒超时争议与对账的唯一证据 |
| `print_log` | 打印日志 | 每次投递一条 |
| `print_ticket` | 厨房工单 | 补打以工单为单位；`items_json` 存菜品快照 |
| `setting` | 键值设置 | 值是 JSON 或纯文本 |
| `order_seq` | 单号流水 | 按营业日累计，避免"查最大值 +1"撞号 |

---

## 四、结构性约定

1. **金额一律整数分**，列名以 `_cent` 结尾；
2. **时间一律 TEXT**，本地时间 `YYYY-MM-DD HH:mm:ss`（便于按日期区间做字符串比较）；
3. **明细保存名称快照**（菜名、分类名、单位），避免改名后历史小票失真；
4. **布尔用 INTEGER 0/1**；
5. **`order` 是 SQL 保留字**，任何语句里都必须写成 `"order"`；
6. **迁移 SQL 必须写死**（不拼字符串、不按条件生成）——
   SQLite 会把 `CREATE TABLE` 原文存进 `sqlite_master`，文本一变结构比对就报漂移；
7. **改结构用追加迁移，不改基线**：新库从基线建，已有库靠追加迁移升上来。

---

## 五、改结构时的同步清单

漏一处就会在运行期炸：

- [ ] `Migrations.cs` —— 追加新迁移（**不要改基线**）
- [ ] `YuPos.Domain/Entities/` —— 实体类
- [ ] `Tables.cs` —— 注册表（`EntityColumnCoverageTests` 会检查表与实体一一对应）
- [ ] 基准快照 —— `UPDATE_SCHEMA_BASELINE=1 dotnet test` 重新生成，并把 diff 一起提交
- [ ] 本文档

---

## 六、初始数据

空库是"用不了"的状态（没操作员进不去、没桌台主页是空的），
所以迁移完立刻补齐缺失数据（`DatabaseSeeder`）：**只补缺的、不覆盖已有的**。

| 数据 | 初始内容 |
|---|---|
| 操作员 | 收银员（免口令） |
| 桌台 | 大厅 1~12、包间 1~4 |
| 分类与菜品 | 热菜 / 凉菜 / 主食 / 酒水饮料，共 10 道**示例菜** |

> 示例菜单只是为了让程序一开始就能跑通，**正式使用前请在「菜单管理」里改成自家菜单**。

# 旧版测试基线 → C# 测试映射

> 这份表回答一个问题：**旧版那 239 + 137 + 8 页测试所守的东西，C# 版守住了没有。**
>
> 为什么必须逐项对：那些断言不是凭空写的，是过去二十多个提交踩坑换来的。
> 重构时"新测试看起来都过了"绝不等于"旧版守住的都还在" ——
> 漏掉一条，就等于把当年踩过的坑重新挖开。

状态说明：`[x]` 已覆盖 · `[~]` 部分覆盖 · `[ ]` 尚未开始（标注归属阶段）

---

## 冒烟测试（旧版 239 项）

| 旧版分节 | 归属 | 状态 | C# 对应测试 |
|---|---|---|---|
| 数据库与迁移 | P1 | `[x]` | `SchemaReplicationTests`（6 项：结构逐项一致、v0→v6、v3→v6、幂等、降级拒绝）<br/>`SqliteDatabaseFactoryTests`（PRAGMA/只读） |
| 运行模式（生产 / 模拟） | P2 | `[x]` | `AppModeTests`（13 项：归一化、推断、派生、开关自洽） |
| 打印基础设施 | P3 | `[x]` | `EscPosBuilderTests`（11 项：初始化/汉字模式/加粗字号复位/GB18030/切纸/走纸/条码/钱箱）<br/>`TextLayoutTests`（10 项：显示宽度、两列三列、截断、居中）<br/>`EscPosTraceTests`（5 项：指令清单） |
| 菜单域（增删改查） | P1 | `[~]` | `RepositoryRoundTripTests.菜品往返_布尔与可空字段都要保住`<br/>待补：分类/菜品业务规则（P4 或 P7） |
| 打印机与厨房分单映射 | P3 | `[~]` | `PrintDispatcherTests`（投递分发、未配置打印机的明确回绝）<br/>待补：分类→打印机映射（P4/P7 接界面时） |
| 微信支付 v2 报文与签名 | P6 | `[ ]` | 待 P6（官方向量校验签名）<br/>已完成：`MicropayClassifierTests`、`OrderQueryClassifierTests`（响应语义） |
| 订单号生成 | P2 | `[x]` | `OrderNumberTests`（8 项：递增、补零、跨日、解析、逆运算、非法格式、out_trade_no） |
| 建单 | P2 | `[~]` | `OrderLineCalculatorTests`、`ItemChangeRulesTests`（金额与规则）<br/>待补：落库编排（P4/P5 接界面时） |
| 点单工作台（挂单/取单/桌号） | P2 | `[x]` | `TableNumberTests`（7 项：规范化、排序按数字、打包最后、展示文案） |
| 明细变更留痕（加菜/退菜/临时菜品） | P2 | `[x]` | `OrderLineCalculatorTests`（14 项，含**加菜被退**回归）<br/>`ItemChangeRulesTests`（19 项，含份数越界） |
| 打印排版 | P3 | `[x]` | `PrintTemplateFixtureTests`（**逐字节与旧版完全一致**，10 个用例）+ 不含价格/分类分组/按份拆行/长菜名不截断等断言 |
| 模拟打印机 | P3 | `[x]` | `SimulatedPrintWriterTests`（8 项：txt+bin、抬头内容、指令清单、不落桌面、标签安全化）<br/>`PrintPerformanceTests`（< 100ms 守卫） |
| 生产运维（体检 / 诊断 / 备份） | P8 | `[ ]` | 待 P8 |
| 统一输出目录 | P8 | `[ ]` | 待 P8 |
| 订单列表（大量订单） | P1 | `[x]` | `RepositoryRoundTripTests.订单筛选与汇总_按整个范围统计而非当前页`<br/>（分页不重叠、汇总按全范围、口径与逐行累加一致） |
| 收款编排（模拟模式） | P2 | `[x]` | `MicropayClassifierTests`（22 项）、`OrderQueryClassifierTests`（5 项）<br/>`MicropayPollPolicyTests`（11 项：3s×45s、撤销等待、超时决策、撤销后必须复确认）<br/>`AuthCodeTests`（9 项） |
| 作废与营业汇总 | P2 | `[~]` | `OrderStateMachineTests`（作废是终态、文案区分）<br/>待补：`dailySummary` 按支付方式分组（P4/P5） |

## 自检（旧版 137 项）

| 旧版分节 | 归属 | 状态 | C# 对应测试 |
|---|---|---|---|
| 0) 打包态资源定位 | P10 | `[ ]` | 待 P10（安装包验证） |
| 2) 应用信息 | P5 | `[~]` | `AppPagesTests` 10 项钉住 8 个页面与 7 个导航项（顺序与旧版一致）；顶栏显示店名/机器号/模式/操作员<br/>待补：应用版本与构建信息（P8） |
| 现场真实经营库复核 | P1 | `[x]` | `ProductionDataTests` 8 项：**只读复制**店主机器的真实库后验证 —— 版本 v6、13 表 21 索引与基准一致（结构未漂移）、每列都有实体对应、真实单据的有效数量算法自洽、订单状态与支付方式（含已移除的静态码）都在已知集合内、金额非负。含真实数据的文件已 gitignore，缺失时整组跳过 |
| 11) 设置读写 | P5 | `[~]` | `SettingsStoreTests` 15 项：**与旧版共用同一份 `app.config.json`**、宽容读取（忽略已移除字段、缺字段用默认、损坏不崩）、保存时合并保留未知键、密钥只回显布尔标记<br/>待补：设置界面（P5 页面） |
| 1) 健康自检 | P8 | `[ ]` | 待 P8 |
| 2) 应用信息 | P8 | `[ ]` | 待 P8 |
| 3) 会话与操作员 | P5 | `[~]` | **scrypt 口令校验已完成**：`ScryptCrossVerificationTests` 22 项，用 Node `crypto.scryptSync` 的 8 条向量逐字节验证（含中文/空口令/长口令/特殊字符）；`PasswordHasher` 格式与旧版一致（`scrypt$salt$hash`）<br/>待补：会话界面与操作员增删改（P5 页面） |
| 4) 菜品分类与菜品 | P1 | `[~]` | `RepositoryRoundTripTests`、`FixtureDataTests.基础资料的数量与字段都能正确读出` |
| 5) 打印机配置 | P3 | `[~]` | 投递层已就绪（`PrintDispatcher`/`RawPrinter`）；待补：打印机配置的增删改查（P4） |
| 6) 建单 | P2 | `[~]` | 规则已覆盖（`ItemChangeRulesTests`）；落库编排待 P4 |
| 7) 付款码轮询（USERPAYING → 查询 → 自动落单） | P2 | `[x]` | `MicropayClassifierTests` + `OrderQueryClassifierTests` + `MicropayPollPolicyTests` |
| 8) 厨房出单与补打 | P2 | `[x]` | `KitchenTicketPlannerTests`（14 项：首单增量、加菜退光跳过、已出单不重出、同批合并、无时间戳必须保留） |
| 8) 付款码链路（mock） | P2 | `[x]` | `MicropayClassifierTests`（含 mock 的尾号约定：直接成功 / 待支付 / 余额不足 / 一直等待） |
| 9) 打印回退语义 | P3 | `[~]` | 未配置打印机时 `PrintDispatcher` 明确回绝并给出可操作提示；<br/>待补：系统的打印对话框兜底（P4/P5 接界面时，WPF 侧实现） |
| 10) 作废 | P2 | `[x]` | `OrderStateMachineTests`、`ItemChangeRulesTests.作废必须填原因` |
| 11) 设置读写与密钥不回显 | P8 | `[ ]` | 待 P8 |
| 12) 营业汇总 | P2 | `[~]` | `RepositoryRoundTripTests.订单筛选与汇总`（订单数/已收/应收/待支付/已作废）<br/>待补：按支付方式分组明细 |

## 界面检查（旧版 8 页）

| 旧版页面 | 归属 | 状态 |
|---|---|---|
| 自检面板 / 点单 / 订单详情 / 收银 / 订单管理 / 菜单管理 / 打印机设置 / 系统设置 | P4–P5 | `[~]` P4 已就绪：令牌 1:1 映射（`TokenParityTests` 57 个令牌逐值校验）、控件样式、四段式 `PageLayout`、快捷键表；待 P5 铺 8 个真实页面与逐页布局体检 |

C# 侧要重建的三类界面断言（对应旧版 guicheck）——P5 实现，P4 已备好静态检查：
1. 每页可达 + 有实质内容（不是白屏）；
2. **每页主操作只有 1 个**、且没有"更多"折叠菜单藏主操作；
3. 布局体检：无面板重叠、无内容被裁、长列表能滚到底。

## 尚未覆盖的高价值项（按风险排序）

| 项 | 归属 | 为什么重要 |
|---|---|---|
| ~~打印 `.bin` 与旧版逐字节一致~~ | P3 | **已完成**：10 个用例全一致，并借此抓出"代码页 936 是 GBK 不是 GB18030"这个会丢字符的缺陷 |
| ~~出菜单按份拆行 + 分类分组~~ | P3 | **已完成**：已纳入逐字节基准 |
| 微信 v2 签名对同输入产生相同 sign | P6 | 签名错 = 所有支付失败，且只在真实商户号上暴露 |
| ~~GB18030 编码与纸宽~~ | P3 | **已完成**：改为代码页 54936（完整 GB18030），并有测试守着不要退回 936 |
| 迁移前快照 + 每日备份 | P8 | "升级失败能退回去"的唯一保障 |
| 打印队列与重试 | P8 | 打印机离线时靠人不靠谱 |

## 维护约定

- 新增一个阶段的测试后，**回来更新本表**，把 `[ ]` 改成 `[x]`；
- 任何 `[~]` 都要在"待补"里写清具体缺什么，不留模糊；
- 本表与 `docs/csharp-rewrite-plan.md` 的验收章节相互对应，不要只改一处。

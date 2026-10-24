# 点单/收银重构设计对照（待你确认后再动代码）

面向问题：**订单明细按「原行 / 加菜 / 退菜」分三块展示太乱** + **按钮太多、收银员不知道点哪个**。

---

## 一、参考项目怎么做的

### 1) [cypriotCodder/Restaurant_app](https://github.com/cypriotCodder/Restaurant_app)（Next.js + PostgreSQL + ESC/POS 打印桥）

这是这次找到的最贴近的参考，它的 `orderEdit` 模块把"改单"当成一等公民处理，而且注释里写明了设计取舍：

| 它的做法 | 原文依据（`src/lib/orderEdit.ts`） |
|---|---|
| **加菜不做成订单编辑**，而是"再下一单" | *"adding items is deliberately not supported, because placing a new order already does that and keeps the kitchen's paper trail simpler"* |
| **减菜 = 把该行 `qty` 改小或置 0，并打 `voidedAt` 时间戳**，不删行 | *"Lines are voided rather than deleted, so the record of what was originally ordered survives the correction"* |
| **不信任前端金额**，一律按库存快照重算 | *"prices, which are recomputed from the stored line snapshots, and the resulting total, which is derived here rather than sent"* |
| **改单必须记操作员 + 是否发生在出单之后** | `OrderEdit{ staffId, staffName, changesJson, afterPrint }`，注释：*"an edit after the kitchen ticket printed leaves the kitchen holding paper that no longer matches"* |
| **并发改单用乐观锁**，第二个人被拒 | *"Every write is conditional on the quantity ... the second edit to land is refused as a conflict"* |
| **不允许改到空单** | `empties_order` 错误：空单属于"退单/取消"，有独立流程和理由 |

**它的厨房单长这样**（`src/lib/pos/ticket.ts`，32 列热敏排版）：

改动单时第一行是醒目的 `*** DUZELTME / AMENDED ***`，理由写在注释里：
> *"Loud and first: a cook glancing at the rail must not mistake this for a new order and cook it a second time."*

然后末尾单独一段列变更明细：

```
DEGISIKLIK / CHANGES:
  IPTAL/VOID  Coffee
  2 -> 1      Tea
  (Ali)
```

**数据库演变**（`prisma/migrations/`）也值得抄：`order_edits`、`table_visits`（台位/翻台）、`order_idempotency`、`pos_delivery_claims`（出单认领）都是**独立的、小而专的迁移**，而不是一次塞一大坨。

### 2) 其他参考

- [fuintCatering](https://github.com/fushengqian/fuintCatering) — 餐饮点餐营销系统（收银/配餐/厨房KDS/扫码枪/云打印），业务覆盖最全，适合后面做会员/营销时抄表
- [Amelya](https://github.com/badrlahmidi/Amelya) — 主打**多打印机管理**，厨房分单对口
- [kasir-restoran](https://github.com/Binis-code/kasir-restoran) — POS + KDS + ESC/POS，离线优先
- 本地 [example/iceposv2](example/iceposv2) = [ICEPOS v2.COURAGE](https://gitee.com/janiter/iceposv2)，但它的收银页只有 181 行——因为它没做餐饮加菜退菜，参考价值有限

---

## 二、我的实现 vs 参考做法

| 维度 | 我的实现 | Restaurant_app | 结论 |
|---|---|---|---|
| 加菜 | 追加 `ADD` 明细行，可单独出加菜单 | **不支持**，直接再下一单 | 我们大排档要单独给厨房一张加菜单，**保留 ADD 行是对的**；但要改的是"怎么展示" |
| 退菜 | 追加 `VOID` 留痕行 + 原行算有效数量 | 原行 `qty` 改小 + `voidedAt` | 两者都能追溯。我的 VOID 行**多出一份数据**，是界面变乱的主因 |
| 改单审计 | 记在明细行的 `changed_by/changed_at` | 独立 `OrderEdit` 表，一次改单一条，含 `afterPrint` | **它更干净**：一次改单 = 一条记录、一份变更快照 |
| 改单并发 | 无处理 | 乐观锁（按 qty+status 条件更新） | 我们单机收银可暂不做，但改单前应校验状态 |
| 厨房单变更 | 单独「加菜单/退菜单」两张抬头 | 一张 amendment 单，第一行大字 `AMENDED` | 我们两个抬头其实更直白，**保留**，但补上"变更摘要"一段 |

**结论：数据层不用推翻**，问题集中在**界面把它 1:1 摊开给收银员看**了。

---

## 三、界面重构方案（针对你提的两个痛点）

### 痛点 1：明细分三块 → 改成一张清单

**现在**（三个 `<tr>` 循环 + `saved/added/voided` 三种底色）：

```
① 原始区：  小炒肉 2  已退1  ￥42.00   [退菜]
② 加菜区：  [加菜] 拍黄瓜 +1  ￥12.00   [退菜]
③ 已退区：  [退菜] ~~小炒肉~~ -1  ￥-42.00  [撤销退菜]
```

**改成**（一张清单，状态用标签，退菜折进同一行）：

```
菜品                数量          金额        操作
小炒肉              2 → 1       42.00      [减] [退]
   └ 加菜 拍黄瓜     +1          12.00      [减] [退]
啤酒                 3           18.00      [减] [退]
────────────────────────────────────────────
已退 1 项（可展开查看/撤销）
合计                              72.00
```

要点：
- **原行和加菜行在同一张表里**，加菜带一个 `加` 小标签，不再单独开区块
- **退菜不再是独立一行**：原行直接显示 `2 → 1`，差值就是退掉的份数；被整行退掉时那行变灰划掉
- **已退记录默认折叠**（一行"已退 N 项 ▸"），需要查/撤销时展开——这才是"额外标明"而不干扰主流程
- 明细与"这张单有没有出过厨房单"解耦：出单状态不用颜色表达，放到出单按钮上

### 痛点 2：按钮太多 → 按"当前状态"只留该做的

**现在**（8 个按钮平铺）：保存加菜 / 打加菜单 / 打退菜单 / 送未出过的单 / 作废整单 / 去收银 / 退菜 / 撤销退菜

**改成**：主操作区就 2 个按钮，随状态变化；其余收进"更多"

| 状态 | 主按钮 | 次按钮 | 收进"更多 ▾" |
|---|---|---|---|
| 新建（草稿） | **下单** | 清空 | — |
| 待支付·有未出单的变更 | **出单到厨房**（角标显示几条） | 去收银 | 补打工单、改桌号、作废 |
| 待支付·无未出单变更 | 去收银 | 加菜 | 补打工单、改桌号、作废 |
| 已支付 | 打小票 | — | 补打工单 |

关键：**"打加菜单/打退菜单"合并成一个「出单到厨房」**——收银员不需要知道是加菜还是退菜，只管"有变更要送厨房"。系统内部按类型拆成加菜单/退菜单（厨房那边抬头不变）。

### 顺带修掉的结构问题

| 现在 | 改成 |
|---|---|
| `mode: draft\|edit` 驱动两套界面，1037 行单文件 | `/order`（选菜开单）+ `/order/:id`（当前单详情，加菜退菜都在这） |
| `pendingAdds` 语义随 mode 漂移 | 草稿车只在 `/order`；`/order/:id` 只有"已落库的单" |
| 收银页自己算钱（819 行） | 收银页复用同一份订单详情组件，只加"结算面板" |
| 厨房工单只在点单页 | 抽成 `KitchenTicketsPanel` 组件，点单/收银/订单管理都能用 |

---

## 四、建议的执行顺序（等你点头）

1. **先做明细清单合并**（痛点 1，只动 `OrderPage.vue` 展示层，**不碰数据层**，风险最低）
2. **再做按钮收敛**（痛点 2，同上，纯前端）
3. 然后才拆路由/组件（结构重构，需要改 4~5 个文件）
4. 数据层**暂不动**——除非你确认要照 Restaurant_app 那样把改单审计收敛成独立 `OrderEdit` 表

第 1、2 步做完你就能在界面上看到效果，不满意再调，不用一次大改。

---

## 五、需要你拍板的点

1. **已退记录默认折叠还是展开？** 我倾向折叠（"已退 N 项 ▸"），主流程只看有效菜。
2. **「出单到厨房」合并成一个按钮**够不够？还是你习惯分开的加菜单/退菜单按钮？
3. **加菜是否要限制"只能加一次"**（照参考项目那样更简单）？我倾向不限，因为我们本来就要给厨房单独出加菜单。

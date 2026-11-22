# 结构收敛（2026-11-22）

> 这一轮不动业务、不改数据库、不加功能。
> 目标只有一个：**把"同一个东西有两种写法"的地方合并成一种**，
> 让"忘了改一处"从"静默出错"变成"编译报错或测试变红"。

版本仍是 **0.1.2**，`PRAGMA user_version` 仍是 **6**，schema 零变化。

---

## 一、为什么"臃肿"不等于"代码多"

当时的体量：源码 20880 行、6 个项目、969 个用例、0 警告。这个规模对店内收银系统是健康的，
砍不掉一半。真正让维护变难的是下面三处**双写**——同一份数据、同一件事，有两个地方各写一遍。

三处的共同点：**编译器不会说话，测试也不会说话**，直到店主发现"改了没用"或"金额不对"。

---

## 二、三处双写（都已消除）

### 1. `app-config.json` 的 settings 段有两个写者 —— 键名还不一样

**现象**

| 写者 | 写法 | 产出键 |
|---|---|---|
| `AppConfigFile.Save` | `JsonSerializer` + camelCase | `pay.wxPay.appId` |
| `SettingsStore.SaveTo` | 30 行手写映射 | `pay.wxpay.appid` |

读的一端（`SettingsStore.Parse`）只认后者。于是文件里长期并存两组键，
新写的那组是死数据，"哪份为准"取决于最后是谁保存的。

没炸的原因只是巧：内存里的 `AppSettings` 恰好是权威副本。
一旦"谁先写"的顺序变化，就是升级后微信配置回滚。

**做法**

- `AppSettings` 上用 `[JsonPropertyName]` 把旧键名钉死
  （`WxPay` → `wxpay`、`AppId` → `appid`），两个写者从此产出同一个键名，旧配置一字不改仍能读。
- `HasApiKey` 加 `[JsonIgnore]`（派生值不落盘）。
- `SettingsStore` 的手写读（37 行）与写（30 行）改成"序列化 + 递归合并"，
  删掉 `String`/`Int`/`Bool`/`Object` 四个辅助方法。
  合并语义保留：旧版还在用的 `pay.defaultMode` 之类未知键原样留着。

**守卫**：`SettingsRoundTripTests`

| 用例 | 守什么 |
|---|---|
| `每个可写设置项都能存盘读回` | **反射驱动，不列名单**。以后加任何设置项自动被覆盖 |
| `写出的配置里没有新旧两套键` | 文件里不许出现 `wxPay` / `appId` / `hasApiKey` |
| `一个字段写坏只丢那一段` | 手改坏一个字只回退那一段，不连累店名与打印机 |
| `数字写成字符串也能读` | `"paperCols": "32"` 要认（现场真出现过） |
| `段写成null也不会崩` | `"wxpay": null` 不能变成 Normalize 里的 NRE |

反射那条是关键：这个项目历史上"哑开关"（口令哈希、`verifyDelivery`、`verifyTimeoutMs`）
都是**没人想起来加测试**造成的。现在想起来与否不影响覆盖。

### 2. 解析整份失败 → 一个错字重填一遍配置

一次性 `Deserialize<AppSettings>` 的性质：任何一段里有一个读不动的值，整份抛异常，
调用方回退默认值——店名、打印机、微信配置一起没。

改成**逐段解析**（app / receipt / kitchen / printer / pay），坏的只是那一段。

反向验证：去掉 `Section<T>` 的 `JsonException` 容错 → `一个字段写坏只丢那一段` 立刻变红。

### 3. 微信的三套 `SUCCESS` 混着写

`"SUCCESS"` 在这套系统里同时是：

- `return_code` / `result_code` —— 通信与受理成功
- `trade_state` —— **钱到账了**

值一样，含义不一样。混着写的后果就是"拿 return_code 当支付成功"，也就是**没付款显示已付款**。

**做法**：新增 `Domain/Payments/WxProtocol.cs`

- `WxReturnCode.Success` / `Fail`
- `WxTradeState.Success` / `UserPaying`

src 内 `"SUCCESS"` 的使用点归零。

**守卫**：`StatusLiteralTests` —— 扫 `dotnet/src` 全部 `.cs`，剥掉注释后禁止出现
`"SUCCESS"` / `"PENDING"` / `"PAID"` / `"CANCELLED"` / `"VOID"` 字面量。
白名单只有 5 个"常量定义处"文件。

---

## 三、顺手修掉的两个真问题

### 1. 营业日切点的收敛挪进 `Normalize()`

越界的 `bizDayCutHour`（如手改成 25）原来只在 `SettingsStore` 的手写读取里收敛。
读取改走反序列化后这条防线会丢，所以挪进 `Normalize()`：**凡加载过的设置都必须经过它**。

留着不修的后果：凌晨那几单会被算到另一天，营业额、单号流水、对账区间全跟着变，
而界面上看不出任何异常。

### 2. 收款 / 退菜 / 作废 / 重打失败后界面不刷新

失败往往不是"什么都没发生"，而是"这条数据已经不是刚才的样子了"：
已收款、已被别处作废、工单已被重打过。
原来这四种情况都只弹一句原因，列表停在旧状态——人看到"失败"就再点一次，越点越困惑。

四处都补上刷新。**顺序有讲究**：`CashierPage` 的 `ReloadPending` 选中单据时会走
`LoadSelection` 里的 `HideMessage`，所以必须"先刷新、再提示"，反过来提示会被抹掉。

---

## 四、文件拆分

`PrintService.cs` 1420 行、57 个成员 → 四个文件，`partial class`，可见性一字未动：

| 文件 | 行数 | 职责 |
|---|---|---|
| `PrintService.cs` | 743 | 类型定义 + 构造 + 编排（出单 / 小票 / 补打 / 投递） |
| `TicketLedger.cs` | 309 | 工单簿记与日志、`TicketContent` 落库格式与解析 |
| `SpoolSyncer.cs` | 189 | 与 Windows 打印后台对表 |
| `PrintWording.cs` | 72 | 文案与判定（纯函数，改得最勤） |

落库格式与解析刻意放在同一个文件：格式改了解析没跟上，补打会**静默少行**，
而少的行没人会发现，直到厨师说"这桌的鱼没单"。

---

## 五、明确不做的（附理由，免得以后反复讨论）

| 不做 | 理由 |
|---|---|
| 引入 MVVM / CommunityToolkit | 5813 行 code-behind 改成 VM 是两周工作量 + 全部界面回归，收益是"更规范"不是"更少 bug" |
| 引入 DI 容器 | `AppServices` 单点装配已经解决"只有一个真相"，容器只增加间接层 |
| 合并 6 个项目 | 分层是这套系统唯一的架构约束，`LayerDependencyTests` 正守着它 |
| 删 legacy 升级路径 | 约 250 行，但只要有第二台机器还停在 v2，删了就是丢菜单 |
| 把 22 处 `catch (DomainException)` 收敛成统一包装 | 有五种形态（带前缀/不带前缀/要返回字符串/要附加焦点/要计数），统一签名要传四五个参数，省下的行数换不回可读性。`PrintQueuePage.Run()` 已是个好样板 |
| 改 View 的 `Reload()` 为事件驱动 | 26 处手工刷新确实是 bug 温床，但事件总线会把"刷新时机"从显式变隐式 |

---

## 六、这一轮的净变化

| 项 | 变化 |
|---|---|
| 源码 | −63 行（净），但重点是消掉两处静默失效与一处键名冲突 |
| 用例 | 969 → 976（+7 条守卫） |
| 警告 | 0（`-warnaserror` 全程） |
| schema | 不变（v6） |
| 行为 | 业务零变化；唯一可见变化是"失败后界面会刷新" |

**新增的守卫测试清单**（今后改动别绕过它们）：

- `Settings/SettingsRoundTripTests.每个可写设置项都能存盘读回`
- `Settings/SettingsRoundTripTests.写出的配置里没有新旧两套键`
- `Settings/SettingsRoundTripTests.一个字段写坏只丢那一段`
- `Settings/SettingsRoundTripTests.数字写成字符串也能读`
- `Settings/SettingsRoundTripTests.段写成null也不会崩`
- `Architecture/StatusLiteralTests.支付状态不许写成裸字面量`
- `Architecture/StatusLiteralTests.订单状态不许写成裸字面量`

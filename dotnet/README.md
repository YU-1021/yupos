# yupos C# 版（重构中）

这是收银系统的 C# 重构工程。**同一仓库、同一分支（`csharp-rewrite`）、同一个数据库**。

- 工作清单与阶段验收：`../docs/csharp-rewrite-plan.md`
- 旧版（Node + Electron）代码保留在仓库根目录的 `src/`、`shared/`、`scripts/`，
  作为**对照基线与回滚参照**，不要删

## 环境要求

| 项 | 版本 | 说明 |
|---|---|---|
| .NET SDK | **10.0.x** | `dotnet --version` 必须 >= 10。.NET 8/9 都在 2026-11 到期 |
| OS | Windows 10 IoT Enterprise LTSC 2021+ | 主流支持到 2027-01，扩展支持到 2032-01 |

`global.json` 已把 SDK 钉在 10.0.403（`rollForward: latestFeature`），
所以装了更新补丁也不会莫名换大版本。

## 构建与测试

```bash
cd dotnet

# 构建（警告即错误，这是硬门禁）
dotnet build YuPos.sln -warnaserror

# 单测（用 Release：见下面的说明）
dotnet test YuPos.sln -c Release -warnaserror

# 只跑某一类
dotnet test YuPos.sln -c Release --filter "FullyQualifiedName~Architecture"
```

**提交前必须两条都绿。** 半成品不提交。

### 为什么单测要加 `-c Release`

口令校验用的是 scrypt（N=16384, r=8），是**计算密集**代码：

| 配置 | 单次派生 | 435 项全量墙钟 |
|---|---|---|
| Debug | 约 0.8 秒 | 约 59 秒 |
| **Release** | **约 0.1 秒** | **约 15 秒** |

Release 下 105ms/次，与旧版 Node 的 `crypto.scryptSync`（80–120ms）同一量级；
Debug 关掉了优化，慢约 8 倍。安全相关的用例要跑几十次派生，差别就很明显了。

`dotnet test` 默认用 Debug，所以门禁命令显式写 `-c Release`。
调试单个用例时仍可用 Debug（慢一点无所谓）。

## 目录与依赖方向

```
dotnet/
├── YuPos.sln
├── global.json                  # SDK 版本钉死
├── Directory.Build.props        # 全解决方案统一规约（Nullable / 警告即错误 / 版本号）
├── .editorconfig                # 代码风格（可被构建检查）
├── src/
│   ├── YuPos.Domain/            # 领域模型 + 业务规则 —— 不依赖任何东西
│   ├── YuPos.Data/              # SQLite 仓储与迁移 —— 依赖 Domain
│   ├── YuPos.Hardware/          # 打印/钱箱/秤/客显 抽象与实现 —— 依赖 Domain
│   └── YuPos.App/               # WPF 界面与启动编排 —— 依赖以上全部
└── tests/
    ├── YuPos.Tests/             # xUnit
    └── fixtures/                # 现场数据库夹具（不入库，见该目录 README）
```

依赖方向**只能单向**，由 `Architecture/LayerDependencyTests` 守卫：

```
Domain  ←  Data
   ↑    ←  Hardware
   └────── App
```

## 界面：HandyControl 3.5.1

界面库用 **HandyControl 3.5.1**（MIT，零传递依赖）。分工与配套约定写在
`../docs/csharp-rewrite-plan.md` 的 §4.2，这里只记最容易犯的三条：

1. **写隐式样式必须 `BasedOn` 库的样式**（`BasedOn="{StaticResource {x:Type Button}}"`）——
   不写 `BasedOn` 就是把库那份整份扔掉，症状是"引了库，界面没变"。
   隐式样式里**只补尺寸/字号/行为**，外观仍归库。
2. **别开 `.NET 10` 的 `ThemeMode`（Fluent）**：与 HandyControl 模板互相覆盖。
3. **引用库的画笔/样式用 `{DynamicResource}`**，换皮肤才会跟着变。
4. **库把 `Button` 的高度写死 28、字号写死 12**（`ButtonBase` 层）。
   两行内容的按钮会被裁 —— 点菜页菜品卡片的价格就是这么被切掉的。
   已在 `AppTheme.xaml` 里用一条隐式 Button 样式改回 `Height="Auto"`，
   并用 `ButtonLayoutTests` 量像素守住。

界面回退锚点：tag `pre-ui-refactor`（引入 HandyControl 之前的 `csharp-rewrite`）。

## 三条硬规矩

1. **业务规则只允许出现在 `YuPos.Domain`**。
   旧版把 59 处规则散在 IPC 层，换个入口就绕过规则 —— 这是本次重构要修掉的核心问题。
2. **订单状态走显式状态机**，不再到处写 `status == "PAID"`。
3. **明细保持追加式留痕**（`NORMAL`/`ADD`/`VOID`，加菜也能退，不物理删除）。
   这是旧版二十多个提交踩坑换来的，不要"优化"掉。

## 关键步骤：结论必须是"敢负责的事实"

出单、打小票、补打、收款这四件事，**每一步的结论都会一路带到界面**，不再压缩成一个 bool：

| 结论 | 含义 | 界面 |
|---|---|---|
| 已确认（Ok / Confirmed） | 有证据：打印作业真的离开队列了；微信明确返回成功 | 绿字 |
| 已提交未确认（Degraded / Spooled / UNCONFIRMED） | 交给打印后台了，但**没能证明纸出来了** | 黄/红字 + 进待补打 |
| 未送达（Failed） | 明确没成（缺纸、脱机、没配打印机） | 红字 + 进待补打 |
| 状态不明（Unknown） | 钱可能收了也可能没收，**只能人工核对，不许重收** | 红条 + 自检面板 |

- **`WritePrinter` 成功 ≠ 纸出来了**。所以投递前会查打印机状态（缺纸/脱机/盖子没开就不投），
  投递后按作业号轮询 `GetJob`：作业离开队列才算"已确认"。
- 一次出单如果 3 张里有 1 张没送达，结论是**部分送达**，不会被说成成功。
- 顶栏红条会把"待补打的纸"和"待核对的收款"直接摆出来，点它进自检面板；
  **不会自己消失**，直到事情真的处理掉。
- 收款在调微信**之前**先写一行 `pay_transaction(WAITING)`；断电/崩溃后会留着这一行，
  对账把它列成"这笔钱结果不明，去微信后台核对"。

### 新增的两个打印配置（`app-config.json` 的 `settings.printer`）

| 键 | 默认 | 作用 |
|---|---|---|
| `verifyDelivery` | `true` | 投递后是否去打印后台确认作业真的打完了。关掉之后最多只能报"已提交，未确认" |
| `verifyTimeoutMs` | `2000` | 确认最多等多久（夹在 200..10000）。等不到就报"已提交未确认"，不报成功也不报失败 |

## 打印相关的两个坑（已填，别再踩）

1. **GB18030 需要显式注册 provider**：.NET Core 起不再默认提供遗留代码页，
   `Encoding.GetEncoding(936)` 会抛 `NotSupportedException`。
   统一走 `YuPos.Hardware.Printing.Gb18030`，不要自己 `GetEncoding`。
2. **不能开 `InvariantGlobalization`**：开了就拿不到代码页 936，中文小票直接乱码，
   而且本机单测看不出来（要实机才炸）。`EnvironmentTests` 会拦住这个改动。

## 数据

- 库路径与旧版**完全相同**：`%APPDATA%\yupos\data\yupos.db`
- **schema 冻结**：一张表、一个字段都不新增或改名。新功能走新迁移，迁移前自动快照
- 所以"升级"只是换程序、不动数据；出问题卸回旧版，库仍然能读

### 配置在文件里，数据库只放订单

| 文件 | 放什么 | 谁在改 |
|---|---|---|
| `menu.json` | 分类 + 菜品（价格、单位、助记码、出品口）+ 分类→出品口绑定 | **店主自己用记事本改** |
| `app-config.json` | 店内设置 + 桌台 + 操作员 + 打印机（含口令哈希） | 程序界面，也可以记事本改 |

数据库只剩 7 张与生意有关的表（订单、明细、支付、支付日志、打印日志、厨房工单、单号流水）——
`category` / `dish` / `dining_table` / `operator` / `printer` / `category_printer` / `setting`
在 **v3 迁移**里已经删除。空库 + 空配置目录也能直接开门：默认「收银员」+ 大厅 12 桌 + 房间 4 间 + 示例菜单
由文件层的 `DefaultDocument()` 给出。

> 老的 `%APPDATA%\yupos\app.config.json` 只在**首次启动**被读一次并并进 `app-config.json`（启动告警里会提示），之后那份旧文件可以删掉。设置改完**重启生效**（菜单有「重新读取文件」，设置没有）。

两个文件都在**程序目录**（跟 exe 放一起）；目录不可写时（装进 `Program Files`）
自动落到 `%APPDATA%\yupos\`。真实路径在「首页」「菜单管理」「桌台管理」页面上直接显示。

改价步骤：

1. 记事本打开 `menu.json`，把 `"priceYuan": "28.00"` 改成 `"30.00"`
2. 保存
3. 回程序点「菜单管理 → 重新读取文件」（或者直接重启）

**历史订单不受影响**：订单明细里存的是下单当时的菜名与价格快照，
改价只影响之后的新单。

写文件的规矩：

- 先写 `.tmp` 再原子替换（写到一半断电不会留下半个 JSON）
- 每次写之前把旧文件留成 `menu.json.bak.<时间戳>`，保留最近 10 份
- 主文件解析失败时**自动回退最近一份备份**，并在首页告警区提示；
  连备份都没有才拒绝启动，并指出文件绝对路径

校验宽度（与程序里一致）：菜名**同一个分类内**唯一、分类名全局唯一、
价格必须非负且最多两位小数、菜品 id 不得撞号、菜品必须指向存在的分类。

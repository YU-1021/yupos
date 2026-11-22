namespace YuPos.Data.Sqlite;

/// <summary>
/// 数据库结构定义。
///
/// <para>
/// <b>2026-11-01 重新设计</b>：原先的 6 个迁移是从旧版 Node 逐字抄过来的，
/// 目的是保证"新旧两版结构完全一致"。现在旧版已确定不再使用（C# 版是唯一方向），
/// 且尚未进入正式生产，所以把 6 个迁移<b>合并成一份干净基线</b>：
/// </para>
/// <list type="bullet">
///   <item>原先用 <c>ALTER TABLE</c> 逐次加出来的列，折叠进 <c>CREATE TABLE</c>，一处定义；</item>
///   <item>补上原先缺失的外键（<c>print_ticket.order_id</c>、<c>print_log.order_id</c> 等）；</item>
///   <item>补上缺失的索引（<c>order_item.ref_item_id</c>，退菜追溯要按它查）；</item>
///   <item>给取值封闭的枚举列加 <c>CHECK</c> 约束 —— 让"写错一个状态值"在落库时就被拦住，
///     而不是等到报表里出现一个谁也不认识的状态；</item>
///   <item>新增 <c>dining_table</c>（桌台），支撑桌台图与桌台管理。</item>
/// </list>
///
/// <para>
/// 结构性约定（务必遵守，否则数据会变得难以维护）：
/// </para>
/// <list type="bullet">
///   <item>金额一律整数<b>分</b>，字段名以 <c>_cent</c> 结尾；</item>
///   <item>时间一律 TEXT，本地时间 <c>YYYY-MM-DD HH:mm:ss</c>，便于按日期区间做字符串比较；</item>
///   <item>明细保存菜品名/分类名<b>快照</b>，避免改名后历史小票失真；</item>
///   <item>布尔用 INTEGER 0/1；</item>
///   <item><c>order</c> 是 SQL 保留字，SQL 里必须写成 <c>"order"</c>。</item>
/// </list>
///
/// <para>
/// <b>改结构时必须同步的地方</b>（漏一处就会在运行期炸）：
/// 实体类（<c>YuPos.Domain.Entities</c>）、<see cref="Tables"/> 注册表、
/// 结构快照基线（<c>tests/fixtures/expected-schema.txt</c>，用
/// <c>UPDATE_SCHEMA_BASELINE=1 dotnet test</c> 重新生成）、
/// 以及 <c>docs/database-schema.md</c>。
/// </para>
/// </summary>
internal static class Migrations
{
    /// <summary>最新结构版本（v1 基线 / v2 菜单解绑 / v3 配置搬文件 / v4 金额与数量约束）</summary>
    public const int LatestVersion = 6;

    /// <summary>
    /// 全部迁移。
    /// </summary>
    /// <remarks>
    /// 只有一份基线：新库直接从它建起。
    /// <b>将来改结构</b>时追加一个 <c>new(4, "…", M004…)</c>，
    /// <b>不要</b>去改基线 —— 已经有库是按基线建好的，改了它们就与新库不一致了。
    /// </remarks>
    public static readonly IReadOnlyList<Migration> All =
    [
        new(1, "baseline", Baseline),
        new(2, "order_item 解绑 dish 外键", M002OrderItemDishFkRemoved),
        new(3, "配置搬出数据库：重建 5 表去外键、删除 7 张配置表", M003ConfigOutOfDatabase),
        new(4, "金额与数量非负 + dish_id 索引 + 历史支付方式", M004MoneyGuards),
        new(5, "订单优惠金额 discount_cent", M005DiscountCent),
        new(6, "print_ticket 记住打印作业号与核实时刻", M006PrintTicketJobId)
    ];

    /// <summary>
    /// v2：<c>order_item.dish_id</c> 去掉指向 <c>dish(id)</c> 的外键。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么必须解</b>：菜单已经搬到 <c>menu.json</c>（用户定稿：数据库只放订单）。
    /// 店主在文件里手写一道新菜后，那行的 id 在 <c>dish</c> 表里并不存在 ——
    /// 带着外键，这道菜<b>一点就报</b> <c>FOREIGN KEY constraint failed</c>，
    /// 而菜单文件本身是合法的。所以 <c>dish_id</c> 从"外键引用"降级为
    /// "历史引用"：值还留着（能查"这道菜卖过多少"），但不再参与完整性约束。
    /// </para>
    /// <para>
    /// <b>为什么用表重建</b>：SQLite 删不掉已存在的外键。
    /// 建新表 → 拷数据 → 删旧表 → 改名 → 重建索引，与 v1 时代修 <c>print_ticket</c> 同一套做法。
    /// </para>
    /// <para>
    /// <b>为什么开头是 <c>defer_foreign_keys</c></b>：迁移在事务里跑，
    /// 而 <c>PRAGMA foreign_keys</c> 在事务内不生效；<c>defer_foreign_keys</c>
    /// 才是事务内可用的开关，它把外键校验推到 COMMIT。
    /// <c>order_item</c> 只被子查询与自引用（<c>ref_item_id</c>）指着，
    /// 迁移完的结构一致，COMMIT 时校验自然通过（有用例专门验证这一点）。
    /// </para>
    /// </remarks>
    private const string M002OrderItemDishFkRemoved = """
        PRAGMA defer_foreign_keys = ON;

        CREATE TABLE order_item_v2 (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id           INTEGER NOT NULL REFERENCES "order"(id) ON DELETE CASCADE,
          dish_id            INTEGER,                       -- 只是历史引用，不再外键约束（菜单在 menu.json）
          dish_name          TEXT    NOT NULL,              -- 快照
          category_id        INTEGER,
          category_name      TEXT,                          -- 快照
          price_cent         INTEGER NOT NULL,
          qty                INTEGER NOT NULL DEFAULT 1,     -- 原始行份数；加菜/退菜行为 0
          amount_cent        INTEGER NOT NULL,
          unit               TEXT    NOT NULL DEFAULT '份',  -- 下单时的单位快照（斤/份）
          remark             TEXT,                          -- 菜品备注（少辣 / 免葱）
          print_kitchen      INTEGER NOT NULL DEFAULT 1 CHECK (print_kitchen IN (0, 1)),
          kitchen_printer_id INTEGER,
          printed_qty        INTEGER NOT NULL DEFAULT 0,     -- 已派发份数（含失败也记，避免重复轰炸厨房）
          change_type        TEXT    NOT NULL DEFAULT 'NORMAL'
                                     CHECK (change_type IN ('NORMAL', 'ADD', 'VOID')),
          change_qty         INTEGER NOT NULL DEFAULT 0,     -- ADD=本次加几份；VOID=本次退几份
          seq                INTEGER NOT NULL DEFAULT 0,     -- 展示顺序：临时菜品用负数置顶
          is_custom          INTEGER NOT NULL DEFAULT 0 CHECK (is_custom IN (0, 1)),
          ref_item_id        INTEGER REFERENCES order_item(id), -- 退菜行指向被退的那一行
          change_printed     INTEGER NOT NULL DEFAULT 0 CHECK (change_printed IN (0, 1)),
          changed_by         INTEGER REFERENCES operator(id),
          changed_at         TEXT,
          printed_ticket_id  INTEGER,                        -- 归属的厨房工单
          slip_printed       INTEGER NOT NULL DEFAULT 0 CHECK (slip_printed IN (0, 1)),
          created_at         TEXT    NOT NULL
        );

        INSERT INTO order_item_v2
            (id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at)
        SELECT
             id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at
        FROM order_item;

        DROP TABLE order_item;

        ALTER TABLE order_item_v2 RENAME TO order_item;

        CREATE INDEX IF NOT EXISTS ix_item_order ON order_item(order_id);
        CREATE INDEX IF NOT EXISTS ix_item_change_type ON order_item(order_id, change_type);
        CREATE INDEX IF NOT EXISTS ix_item_ref ON order_item(ref_item_id);
        """;

    /// <summary>
    /// v3：配置搬出数据库 —— 重建 5 张表去掉 operator / printer 外键，删掉 7 张配置表。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么</b>：用户定稿"数据库只放订单"。桌台/操作员/打印机已经搬进 <c>app-config.json</c>，
    /// 菜单在 <c>menu.json</c>。留着那 7 张表只有一个后果：<b>两张嘴说同一件事</b> ——
    /// 有人在文件里加了人，库里查不到；库里的旧行又没人更新。删掉才是干净的。
    /// </para>
    /// <para>
    /// <b>顺序不能反</b>：<c>DROP TABLE operator</c> 会被 5 张子表的外键挡住。
    /// 所以先重建子表（去掉外键、列与数据全保留），再删父表。
    /// </para>
    /// <para>
    /// <b>为什么开头是 <c>defer_foreign_keys</c></b>：迁移在事务里跑，
    /// <c>PRAGMA foreign_keys</c> 在事务内不生效，只有它能把校验推到 COMMIT。
    /// </para>
    /// <para>
    /// <b>历史可读性不受影响</b>：<c>order.operator_id</c>、<c>print_log.printer_name</c> 都是
    /// 当时写下的快照值，删掉父表不会让它们变成空 —— 只是不再被约束住。
    /// </para>
    /// </remarks>
    private const string M003ConfigOutOfDatabase = """
        PRAGMA defer_foreign_keys = ON;

        -- ══════════ 1. 重建 5 张子表：去掉 operator / printer 外键 ══════════

        CREATE TABLE "order_v3" (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          order_no      TEXT    NOT NULL UNIQUE,            -- 本地单号，同时作为微信 out_trade_no
          table_no      TEXT,                               -- 桌名 / 牌号（空=打包带走）
          people_count  INTEGER NOT NULL DEFAULT 0,
          total_cent    INTEGER NOT NULL DEFAULT 0,         -- 应收
          paid_cent     INTEGER NOT NULL DEFAULT 0,         -- 实收
          status        TEXT    NOT NULL DEFAULT 'PENDING'
                                CHECK (status IN ('PENDING', 'PAID', 'MAKING', 'DONE', 'CANCELLED')),
          pay_method    TEXT
                                CHECK (pay_method IS NULL OR pay_method IN ('CASH', 'WX_MICROPAY')),
          operator_id   INTEGER,                            -- 开单人（快照，人已搬进 app-config.json）
          confirmed_by  INTEGER,                            -- 收款/作废的经手人（审计用）
          remark        TEXT,
          created_at    TEXT    NOT NULL,                   -- 开台时间（小票上的"开台时间"）
          paid_at       TEXT,                               -- 结单时间（小票上的"结单时间"）
          done_at       TEXT,
          cancelled_at  TEXT,
          cancel_reason TEXT,
          updated_at    TEXT
        );

        INSERT INTO "order_v3"
            (id, order_no, table_no, people_count, total_cent, paid_cent, status, pay_method,
             operator_id, confirmed_by, remark, created_at, paid_at, done_at, cancelled_at,
             cancel_reason, updated_at)
        SELECT
             id, order_no, table_no, people_count, total_cent, paid_cent, status, pay_method,
             operator_id, confirmed_by, remark, created_at, paid_at, done_at, cancelled_at,
             cancel_reason, updated_at
        FROM "order";

        DROP TABLE "order";

        ALTER TABLE "order_v3" RENAME TO "order";

        CREATE INDEX IF NOT EXISTS ix_order_created ON "order"(created_at);
        CREATE INDEX IF NOT EXISTS ix_order_status ON "order"(status);
        CREATE INDEX IF NOT EXISTS ix_order_table ON "order"(table_no);
        CREATE INDEX IF NOT EXISTS ix_order_created_status ON "order"(created_at, status);
        CREATE INDEX IF NOT EXISTS ix_order_status_created ON "order"(status, created_at);

        CREATE TABLE order_item_v3 (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id           INTEGER NOT NULL REFERENCES "order"(id) ON DELETE CASCADE,
          dish_id            INTEGER,                       -- 只是历史引用（菜单在 menu.json）
          dish_name          TEXT    NOT NULL,              -- 快照
          category_id        INTEGER,
          category_name      TEXT,                          -- 快照
          price_cent         INTEGER NOT NULL,
          qty                INTEGER NOT NULL DEFAULT 1,
          amount_cent        INTEGER NOT NULL,
          unit               TEXT    NOT NULL DEFAULT '份',
          remark             TEXT,
          print_kitchen      INTEGER NOT NULL DEFAULT 1 CHECK (print_kitchen IN (0, 1)),
          kitchen_printer_id INTEGER,
          printed_qty        INTEGER NOT NULL DEFAULT 0,
          change_type        TEXT    NOT NULL DEFAULT 'NORMAL'
                                     CHECK (change_type IN ('NORMAL', 'ADD', 'VOID')),
          change_qty         INTEGER NOT NULL DEFAULT 0,
          seq                INTEGER NOT NULL DEFAULT 0,
          is_custom          INTEGER NOT NULL DEFAULT 0 CHECK (is_custom IN (0, 1)),
          ref_item_id        INTEGER REFERENCES order_item(id),
          change_printed     INTEGER NOT NULL DEFAULT 0 CHECK (change_printed IN (0, 1)),
          changed_by         INTEGER,                       -- 经手人（快照，人已搬进 app-config.json）
          changed_at         TEXT,
          printed_ticket_id  INTEGER,
          slip_printed       INTEGER NOT NULL DEFAULT 0 CHECK (slip_printed IN (0, 1)),
          created_at         TEXT    NOT NULL
        );

        INSERT INTO order_item_v3
            (id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at)
        SELECT
             id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at
        FROM order_item;

        DROP TABLE order_item;

        ALTER TABLE order_item_v3 RENAME TO order_item;

        CREATE INDEX IF NOT EXISTS ix_item_order ON order_item(order_id);
        CREATE INDEX IF NOT EXISTS ix_item_change_type ON order_item(order_id, change_type);
        CREATE INDEX IF NOT EXISTS ix_item_ref ON order_item(ref_item_id);

        CREATE TABLE pay_transaction_v3 (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id       INTEGER NOT NULL REFERENCES "order"(id),
          pay_no         TEXT    NOT NULL UNIQUE,
          method         TEXT    NOT NULL
                                 CHECK (method IN ('CASH', 'WX_MICROPAY')),
          amount_cent    INTEGER NOT NULL,
          status         TEXT    NOT NULL DEFAULT 'INIT'
                                 CHECK (status IN ('INIT', 'WAITING', 'SUCCESS', 'FAIL', 'TIMEOUT', 'REVERSED')),
          out_trade_no   TEXT,
          transaction_id TEXT,
          trade_type     TEXT,
          code_url       TEXT,
          trade_state    TEXT,
          err_code       TEXT,
          err_code_des   TEXT,
          auth_code_tail TEXT,
          operator_id    INTEGER,                           -- 快照
          confirmed_by   INTEGER,                           -- 快照
          created_at     TEXT    NOT NULL,
          finished_at    TEXT,
          updated_at     TEXT
        );

        INSERT INTO pay_transaction_v3
            (id, order_id, pay_no, method, amount_cent, status, out_trade_no, transaction_id,
             trade_type, code_url, trade_state, err_code, err_code_des, auth_code_tail,
             operator_id, confirmed_by, created_at, finished_at, updated_at)
        SELECT
             id, order_id, pay_no, method, amount_cent, status, out_trade_no, transaction_id,
             trade_type, code_url, trade_state, err_code, err_code_des, auth_code_tail,
             operator_id, confirmed_by, created_at, finished_at, updated_at
        FROM pay_transaction;

        DROP TABLE pay_transaction;

        ALTER TABLE pay_transaction_v3 RENAME TO pay_transaction;

        CREATE INDEX IF NOT EXISTS ix_tx_order ON pay_transaction(order_id);
        CREATE INDEX IF NOT EXISTS ix_tx_out_trade_no ON pay_transaction(out_trade_no);
        CREATE INDEX IF NOT EXISTS ix_tx_status ON pay_transaction(status);

        CREATE TABLE print_log_v3 (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER REFERENCES "order"(id),
          job_type     TEXT    NOT NULL
                               CHECK (job_type IN ('receipt', 'kitchen', 'slip')),
          printer_id   INTEGER,                             -- 快照
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER,
          status       TEXT    NOT NULL CHECK (status IN ('SUCCESS', 'FAIL')),
          err_msg      TEXT,
          operator_id  INTEGER,                             -- 快照
          created_at   TEXT    NOT NULL
        );

        INSERT INTO print_log_v3
            (id, order_id, job_type, printer_id, printer_name, paper_cols, item_count,
             status, err_msg, operator_id, created_at)
        SELECT
             id, order_id, job_type, printer_id, printer_name, paper_cols, item_count,
             status, err_msg, operator_id, created_at
        FROM print_log;

        DROP TABLE print_log;

        ALTER TABLE print_log_v3 RENAME TO print_log;

        CREATE INDEX IF NOT EXISTS ix_printlog_order ON print_log(order_id);
        CREATE INDEX IF NOT EXISTS ix_printlog_created ON print_log(created_at);

        CREATE TABLE print_ticket_v3 (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER NOT NULL REFERENCES "order"(id),
          ticket_no    TEXT    NOT NULL UNIQUE,
          ticket_type  TEXT    NOT NULL CHECK (ticket_type IN ('NORMAL', 'ADD', 'VOID')),
          printer_id   INTEGER,                             -- 快照
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER NOT NULL DEFAULT 0,
          items_json   TEXT    NOT NULL DEFAULT '[]',
          content      TEXT,
          print_mode   TEXT    NOT NULL DEFAULT 'AUTO'
                               CHECK (print_mode IN ('AUTO', 'MANUAL', 'REPRINT')),
          status       TEXT    NOT NULL DEFAULT 'PENDING'
                               CHECK (status IN ('PENDING', 'SUCCESS', 'FAIL')),
          err_msg      TEXT,
          operator_id  INTEGER,                             -- 快照
          created_at   TEXT    NOT NULL
        );

        INSERT INTO print_ticket_v3
            (id, order_id, ticket_no, ticket_type, printer_id, printer_name, paper_cols,
             item_count, items_json, content, print_mode, status, err_msg, operator_id, created_at)
        SELECT
             id, order_id, ticket_no, ticket_type, printer_id, printer_name, paper_cols,
             item_count, items_json, content, print_mode, status, err_msg, operator_id, created_at
        FROM print_ticket;

        DROP TABLE print_ticket;

        ALTER TABLE print_ticket_v3 RENAME TO print_ticket;

        CREATE INDEX IF NOT EXISTS ix_ticket_order ON print_ticket(order_id, id);
        CREATE INDEX IF NOT EXISTS ix_ticket_status ON print_ticket(status);

        -- ══════════ 2. 删除 7 张配置表（都已搬到 menu.json / app-config.json） ══════════

        DROP TABLE IF EXISTS category_printer;
        DROP TABLE IF EXISTS dish;
        DROP TABLE IF EXISTS category;
        DROP TABLE IF EXISTS dining_table;
        DROP TABLE IF EXISTS operator;
        DROP TABLE IF EXISTS printer;
        DROP TABLE IF EXISTS setting;
        """;

    /// <summary>
    /// v4：给金额与数量加"不许为负"的库级约束、补一条落库索引、认下历史支付方式。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么值得重建三张表</b>：`total_cent` / `paid_cent` / `price_cent` /
    /// `amount_cent` / `qty` / `change_qty` 原来<b>一个约束都没有</b>。
    /// 任何一处计算 bug、任何一次手工改库，都会把负数金额一路带进日报与对账，
    /// 而这种错"看起来都能读，就是不对"，事后极难追。SQLite 加不了 CHECK，
    /// 只能重建表 —— 趁订单还在千级做，成本最低。
    /// </para>
    /// <para>
    /// <b>为什么补 `WX_STATIC_MANUAL` 而不是把它归一化成 `CASH`</b>：
    /// 域里 <c>Order.cs</c> 明确标注它是"历史值，只用于读"，而 v3 的 CHECK 不许存 ——
    /// 于是将来任何重建 <c>order</c> 表的迁移（本条就是）都会因为一行历史数据整条失败。
    /// 归一化会<b>篡改历史账目的支付方式</b>，那是对账依据，不能动；所以补进 CHECK。
    /// </para>
    /// <para>
    /// <b>为什么这次重建是安全的</b>：① 迁移前已有在线一致备份（见
    /// <see cref="DatabaseMigrator.BackUpBeforeMigration"/>）；
    /// ② 迁移期间外键是关的（<c>order_item → order</c> 是 ON DELETE CASCADE，
    /// 不关就会被 <c>DROP TABLE "order"</c> 连坐清空 —— v3 踩过这个坑）；
    /// ③ 外键自检在每个迁移事务内、<b>提交之前</b>跑，违规就回滚，库停在 v3 还能开张。
    /// </para>
    /// </remarks>
    private const string M004MoneyGuards = """
        PRAGMA defer_foreign_keys = ON;

        -- ══════════ 1. "order"：应收/实收非负 + 历史支付方式 ══════════

        CREATE TABLE "order_v4" (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          order_no      TEXT    NOT NULL UNIQUE,            -- 本地单号，同时作为微信 out_trade_no
          table_no      TEXT,                               -- 桌名 / 牌号（空=打包带走）
          people_count  INTEGER NOT NULL DEFAULT 0,
          total_cent    INTEGER NOT NULL DEFAULT 0 CHECK (total_cent >= 0),   -- 应收（不许为负）
          paid_cent     INTEGER NOT NULL DEFAULT 0 CHECK (paid_cent >= 0),    -- 实收（不许为负）
          status        TEXT    NOT NULL DEFAULT 'PENDING'
                                CHECK (status IN ('PENDING', 'PAID', 'MAKING', 'DONE', 'CANCELLED')),
          -- WX_STATIC_MANUAL 是历史值（顾客扫店内静态码 + 收银员人工确认）：
          -- 只用于读，但**必须允许存在于库里**，否则重建本表时会因为一行历史数据整条失败
          pay_method    TEXT
                                CHECK (pay_method IS NULL
                                       OR pay_method IN ('CASH', 'WX_MICROPAY', 'WX_STATIC_MANUAL')),
          operator_id   INTEGER,                            -- 开单人（快照，人已搬进 app-config.json）
          confirmed_by  INTEGER,                            -- 收款/作废的经手人（审计用）
          remark        TEXT,
          created_at    TEXT    NOT NULL,                   -- 开台时间（小票上的"开台时间"）
          paid_at       TEXT,                               -- 结单时间（小票上的"结单时间"）
          done_at       TEXT,
          cancelled_at  TEXT,
          cancel_reason TEXT,
          updated_at    TEXT
        );

        INSERT INTO "order_v4"
            (id, order_no, table_no, people_count, total_cent, paid_cent, status, pay_method,
             operator_id, confirmed_by, remark, created_at, paid_at, done_at, cancelled_at,
             cancel_reason, updated_at)
        SELECT
             id, order_no, table_no, people_count, total_cent, paid_cent, status, pay_method,
             operator_id, confirmed_by, remark, created_at, paid_at, done_at, cancelled_at,
             cancel_reason, updated_at
        FROM "order";

        DROP TABLE "order";

        ALTER TABLE "order_v4" RENAME TO "order";

        CREATE INDEX IF NOT EXISTS ix_order_created ON "order"(created_at);
        CREATE INDEX IF NOT EXISTS ix_order_status ON "order"(status);
        CREATE INDEX IF NOT EXISTS ix_order_table ON "order"(table_no);
        CREATE INDEX IF NOT EXISTS ix_order_created_status ON "order"(created_at, status);
        CREATE INDEX IF NOT EXISTS ix_order_status_created ON "order"(status, created_at);

        -- ══════════ 2. order_item：单价/数量/金额非负 + dish_id 索引 ══════════

        CREATE TABLE order_item_v4 (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id           INTEGER NOT NULL REFERENCES "order"(id) ON DELETE CASCADE,
          dish_id            INTEGER,                       -- 只是历史引用（菜单在 menu.json）
          dish_name          TEXT    NOT NULL,              -- 快照
          category_id        INTEGER,
          category_name      TEXT,                          -- 快照
          price_cent         INTEGER NOT NULL CHECK (price_cent >= 0),
          qty                INTEGER NOT NULL DEFAULT 1 CHECK (qty >= 0),
          amount_cent        INTEGER NOT NULL CHECK (amount_cent >= 0),
          unit               TEXT    NOT NULL DEFAULT '份',
          remark             TEXT,
          print_kitchen      INTEGER NOT NULL DEFAULT 1 CHECK (print_kitchen IN (0, 1)),
          kitchen_printer_id INTEGER,
          printed_qty        INTEGER NOT NULL DEFAULT 0,
          change_type        TEXT    NOT NULL DEFAULT 'NORMAL'
                                     CHECK (change_type IN ('NORMAL', 'ADD', 'VOID')),
          change_qty         INTEGER NOT NULL DEFAULT 0 CHECK (change_qty >= 0),
          seq                INTEGER NOT NULL DEFAULT 0,
          is_custom          INTEGER NOT NULL DEFAULT 0 CHECK (is_custom IN (0, 1)),
          ref_item_id        INTEGER REFERENCES order_item(id),
          change_printed     INTEGER NOT NULL DEFAULT 0 CHECK (change_printed IN (0, 1)),
          changed_by         INTEGER,                       -- 经手人（快照，人已搬进 app-config.json）
          changed_at         TEXT,
          printed_ticket_id  INTEGER,
          slip_printed       INTEGER NOT NULL DEFAULT 0 CHECK (slip_printed IN (0, 1)),
          created_at         TEXT    NOT NULL
        );

        INSERT INTO order_item_v4
            (id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at)
        SELECT
             id, order_id, dish_id, dish_name, category_id, category_name, price_cent,
             qty, amount_cent, unit, remark, print_kitchen, kitchen_printer_id, printed_qty,
             change_type, change_qty, seq, is_custom, ref_item_id, change_printed, changed_by,
             changed_at, printed_ticket_id, slip_printed, created_at
        FROM order_item;

        DROP TABLE order_item;

        ALTER TABLE order_item_v4 RENAME TO order_item;

        CREATE INDEX IF NOT EXISTS ix_item_order ON order_item(order_id);
        CREATE INDEX IF NOT EXISTS ix_item_change_type ON order_item(order_id, change_type);
        CREATE INDEX IF NOT EXISTS ix_item_ref ON order_item(ref_item_id);

        -- v2 摘掉 dish 外键后，连 SQLite 自动建的那条索引也没了：
        -- "这道菜卖过多少"（CountByDish）每一次都在全表扫
        CREATE INDEX IF NOT EXISTS ix_item_dish ON order_item(dish_id);

        -- ══════════ 3. pay_transaction：金额非负 + 历史支付方式 ══════════

        CREATE TABLE pay_transaction_v4 (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id       INTEGER NOT NULL REFERENCES "order"(id),
          pay_no         TEXT    NOT NULL UNIQUE,
          method         TEXT    NOT NULL
                                 CHECK (method IN ('CASH', 'WX_MICROPAY', 'WX_STATIC_MANUAL')),
          amount_cent    INTEGER NOT NULL CHECK (amount_cent >= 0),
          status         TEXT    NOT NULL DEFAULT 'INIT'
                                 CHECK (status IN ('INIT', 'WAITING', 'SUCCESS', 'FAIL', 'TIMEOUT', 'REVERSED')),
          out_trade_no   TEXT,
          transaction_id TEXT,
          trade_type     TEXT,
          code_url       TEXT,
          trade_state    TEXT,
          err_code       TEXT,
          err_code_des   TEXT,
          auth_code_tail TEXT,
          operator_id    INTEGER,                           -- 快照
          confirmed_by   INTEGER,                           -- 快照
          created_at     TEXT    NOT NULL,
          finished_at    TEXT,
          updated_at     TEXT
        );

        INSERT INTO pay_transaction_v4
            (id, order_id, pay_no, method, amount_cent, status, out_trade_no, transaction_id,
             trade_type, code_url, trade_state, err_code, err_code_des, auth_code_tail,
             operator_id, confirmed_by, created_at, finished_at, updated_at)
        SELECT
             id, order_id, pay_no, method, amount_cent, status, out_trade_no, transaction_id,
             trade_type, code_url, trade_state, err_code, err_code_des, auth_code_tail,
             operator_id, confirmed_by, created_at, finished_at, updated_at
        FROM pay_transaction;

        DROP TABLE pay_transaction;

        ALTER TABLE pay_transaction_v4 RENAME TO pay_transaction;

        CREATE INDEX IF NOT EXISTS ix_tx_order ON pay_transaction(order_id);
        CREATE INDEX IF NOT EXISTS ix_tx_out_trade_no ON pay_transaction(out_trade_no);
        CREATE INDEX IF NOT EXISTS ix_tx_status ON pay_transaction(status);
        """;

    /// <summary>
    /// v5：订单表加 <c>discount_cent</c>（优惠金额），把"实收填小就是优惠"这件隐式的事写明。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么值得加一列</b>：现在优惠只是"实收比应收少了多少"，没有字段、没有原因。
    /// 店主月底想知道"这个月让了多少价"只能拿应收减实收自己算，
    /// 而一旦以后有了别的减项（抹零、赠菜、平台补贴），这个差值就说不清是谁了。
    /// </para>
    /// <para>
    /// <b>历史行怎么回填</b>：只有真正收过钱的单（PAID/MAKING/DONE）才可能让过价，
    /// 取 <c>MAX(0, total_cent - paid_cent)</c>；待结与作废的单一律 0 ——
    /// 它们 <c>paid_cent</c> 本来就是 0，直接相减会把"整单未付"算成"打了全折"。
    /// </para>
    /// <para>仍然是表重建（SQLite 加不了列约束），安全性同 v4：备份 → 外键关 → 事务内自检。</para>
    /// </remarks>
    private const string M005DiscountCent = """
        PRAGMA defer_foreign_keys = ON;

        CREATE TABLE "order_v5" (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          order_no       TEXT    NOT NULL UNIQUE,            -- 本地单号，同时作为微信 out_trade_no
          table_no       TEXT,                               -- 桌名 / 牌号（空=打包带走）
          people_count   INTEGER NOT NULL DEFAULT 0,
          total_cent     INTEGER NOT NULL DEFAULT 0 CHECK (total_cent >= 0),   -- 应收
          paid_cent      INTEGER NOT NULL DEFAULT 0 CHECK (paid_cent >= 0),    -- 实收
          discount_cent  INTEGER NOT NULL DEFAULT 0 CHECK (discount_cent >= 0),-- 让价 = 应收 - 实收
          status         TEXT    NOT NULL DEFAULT 'PENDING'
                                 CHECK (status IN ('PENDING', 'PAID', 'MAKING', 'DONE', 'CANCELLED')),
          pay_method     TEXT
                                 CHECK (pay_method IS NULL
                                        OR pay_method IN ('CASH', 'WX_MICROPAY', 'WX_STATIC_MANUAL')),
          operator_id    INTEGER,                            -- 开单人（快照）
          confirmed_by   INTEGER,                            -- 收款/作废的经手人（审计用）
          remark         TEXT,
          created_at     TEXT    NOT NULL,                   -- 开台时间
          paid_at        TEXT,                               -- 结单时间
          done_at        TEXT,
          cancelled_at   TEXT,
          cancel_reason  TEXT,
          updated_at     TEXT
        );

        INSERT INTO "order_v5"
            (id, order_no, table_no, people_count, total_cent, paid_cent, discount_cent, status,
             pay_method, operator_id, confirmed_by, remark, created_at, paid_at, done_at,
             cancelled_at, cancel_reason, updated_at)
        SELECT
             id, order_no, table_no, people_count, total_cent, paid_cent,
             -- 只有真收过钱的单才可能让过价；未结/作废的 paid_cent 是 0，
             -- 直接相减会把"整单未付"算成"打了全折"
             CASE WHEN status IN ('PAID', 'MAKING', 'DONE')
                  THEN MAX(0, total_cent - paid_cent)
                  ELSE 0 END,
             status,
             pay_method, operator_id, confirmed_by, remark, created_at, paid_at, done_at,
             cancelled_at, cancel_reason, updated_at
        FROM "order";

        DROP TABLE "order";

        ALTER TABLE "order_v5" RENAME TO "order";

        CREATE INDEX IF NOT EXISTS ix_order_created ON "order"(created_at);
        CREATE INDEX IF NOT EXISTS ix_order_status ON "order"(status);
        CREATE INDEX IF NOT EXISTS ix_order_table ON "order"(table_no);
        CREATE INDEX IF NOT EXISTS ix_order_created_status ON "order"(created_at, status);
        CREATE INDEX IF NOT EXISTS ix_order_status_created ON "order"(status, created_at);
        """;

    /// <summary>
    /// v6：<c>print_ticket</c> 加"打印作业号"与"核实时刻"两列。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要这两列</b>：打印机预热慢时，投递只能得出"已提交未确认"；
    /// 过几秒要凭 spooler 的作业号回打印后台问一句"作业还在不在" ——
    /// 不在了就说明纸出来了，工单该改成成功。作业号不记下来，那个"未确认"会永远挂着。
    /// </para>
    /// <para>
    /// <b>为什么用 ALTER 而不是重建表</b>：两列都是可空、无约束、无默认值，
    /// SQLite 的 <c>ADD COLUMN</c> 完全够用，且不用搬数据 —— 重建表要重放索引与外键，
    /// 风险比收益大得多。
    /// </para>
    /// <para>
    /// 注：工单队列当前是内存实现，表这里保持与实体一致（有结构守卫盯着）。
    /// </para>
    /// </remarks>
    private const string M006PrintTicketJobId = """
        ALTER TABLE print_ticket ADD COLUMN job_ids TEXT;
        ALTER TABLE print_ticket ADD COLUMN verified_at TEXT;
        """;

    /// <summary>
    /// 完整结构基线（14 张表）。
    /// </summary>
    /// <remarks>
    /// 语句写死不动（不拼字符串、不按条件生成）：SQLite 会把 <c>CREATE TABLE</c> 的原始文本
    /// 存进 <c>sqlite_master</c>，文本一变，结构比对就会报"漂移"。
    /// 唯一允许的变化是"追加新迁移"，不是"改写这里"。
    /// </remarks>
    private const string Baseline =
        """
        -- ═══════════════════════════ 基础资料 ═══════════════════════════

        -- 菜品分类：出菜单与厨房单按它分组
        CREATE TABLE IF NOT EXISTS category (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          name         TEXT    NOT NULL UNIQUE,
          sort_no      INTEGER NOT NULL DEFAULT 0,
          is_enabled   INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
          created_at   TEXT    NOT NULL,
          updated_at   TEXT
        );

        -- 打印机：收银台只区分"打小票"与"打厨房单"两种用途
        CREATE TABLE IF NOT EXISTS printer (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          name         TEXT    NOT NULL,                    -- Windows 打印机名
          usage        TEXT    NOT NULL DEFAULT 'kitchen'
                               CHECK (usage IN ('receipt', 'kitchen')),
          paper_cols   INTEGER NOT NULL DEFAULT 32,         -- 58mm=32 / 80mm=48
          cut_mode     INTEGER NOT NULL DEFAULT 0           -- 0 全切 / 1 半切（80mm 刀片机常用全切）
                               CHECK (cut_mode IN (0, 1)),
          is_default   INTEGER NOT NULL DEFAULT 0 CHECK (is_default IN (0, 1)),
          is_enabled   INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
          remark       TEXT,
          created_at   TEXT    NOT NULL,
          updated_at   TEXT
        );
        -- 同一台 Windows 打印机可以同时登记为小票机与厨房机，所以唯一键带 usage
        CREATE UNIQUE INDEX IF NOT EXISTS ux_printer_name_usage ON printer(name, usage);

        CREATE TABLE IF NOT EXISTS dish (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          category_id        INTEGER NOT NULL REFERENCES category(id),
          name               TEXT    NOT NULL,
          code               TEXT,                          -- 助记码 / 条码，供扫码枪查菜
          price_cent         INTEGER NOT NULL,              -- 售价（分）
          unit               TEXT    NOT NULL DEFAULT '份',  -- 份 / 斤 / 例 …（小票上按它显示数量单位）
          print_kitchen      INTEGER NOT NULL DEFAULT 1 CHECK (print_kitchen IN (0, 1)),
          kitchen_printer_id INTEGER REFERENCES printer(id), -- 指定出品口（空=按分类兜底）
          is_enabled         INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
          sort_no            INTEGER NOT NULL DEFAULT 0,
          remark             TEXT,
          created_at         TEXT    NOT NULL,
          updated_at         TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_dish_category ON dish(category_id);
        CREATE INDEX IF NOT EXISTS ix_dish_code ON dish(code);
        CREATE INDEX IF NOT EXISTS ix_dish_name ON dish(name);
        -- 同一分类下不允许同名菜品（POS 上同名菜无法区分，必须拦在库这一层）
        CREATE UNIQUE INDEX IF NOT EXISTS ux_dish_name_category ON dish(name, category_id);

        -- 分类 → 出品口 的兜底映射（一个分类可映射多台，实现一菜多打）
        CREATE TABLE IF NOT EXISTS category_printer (
          category_id INTEGER NOT NULL REFERENCES category(id) ON DELETE CASCADE,
          printer_id  INTEGER NOT NULL REFERENCES printer(id)  ON DELETE CASCADE,
          PRIMARY KEY (category_id, printer_id)
        );

        CREATE TABLE IF NOT EXISTS operator (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          name          TEXT    NOT NULL UNIQUE,
          pwd_hash      TEXT,                               -- scrypt$salt$hash；空表示免口令
          role          TEXT    NOT NULL DEFAULT 'cashier'
                                CHECK (role IN ('cashier', 'manager')),
          is_enabled    INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
          last_login_at TEXT,
          created_at    TEXT    NOT NULL,
          updated_at    TEXT
        );

        -- ═══════════════════════════ 桌台 ═══════════════════════════

        -- 桌台：点单主页的桌台图按它渲染，分区域（大厅 / 房间 / …）
        -- 订单通过 order.table_no（桌名）关联，所以 name 必须唯一；
        -- 刻意不用外键：历史订单要保留"当时的桌名"，改名后不该被牵动。
        CREATE TABLE IF NOT EXISTS dining_table (
          id         INTEGER PRIMARY KEY AUTOINCREMENT,
          name       TEXT    NOT NULL UNIQUE,
          area       TEXT    NOT NULL DEFAULT '大厅',        -- 区域名，可自由扩展
          sort_no    INTEGER NOT NULL DEFAULT 0,
          is_enabled INTEGER NOT NULL DEFAULT 1 CHECK (is_enabled IN (0, 1)),
          created_at TEXT    NOT NULL,
          updated_at TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_table_area ON dining_table(area, sort_no);

        -- ═══════════════════════════ 订单 ═══════════════════════════

        -- order 是 SQL 保留字，任何语句里都必须写成 "order"
        CREATE TABLE IF NOT EXISTS "order" (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          order_no      TEXT    NOT NULL UNIQUE,            -- 本地单号，同时作为微信 out_trade_no
          table_no      TEXT,                               -- 桌名 / 牌号（空=打包带走）
          people_count  INTEGER NOT NULL DEFAULT 0,
          total_cent    INTEGER NOT NULL DEFAULT 0,         -- 应收
          paid_cent     INTEGER NOT NULL DEFAULT 0,         -- 实收
          status        TEXT    NOT NULL DEFAULT 'PENDING'
                                CHECK (status IN ('PENDING', 'PAID', 'MAKING', 'DONE', 'CANCELLED')),
          pay_method    TEXT                                -- 只允许已实现的收款方式
                                CHECK (pay_method IS NULL OR pay_method IN ('CASH', 'WX_MICROPAY')),
          operator_id   INTEGER REFERENCES operator(id),    -- 开单人
          confirmed_by  INTEGER REFERENCES operator(id),    -- 收款/作废的经手人（审计用）
          remark        TEXT,
          created_at    TEXT    NOT NULL,                   -- 开台时间（小票上的"开台时间"）
          paid_at       TEXT,                               -- 结单时间（小票上的"结单时间"）
          done_at       TEXT,
          cancelled_at  TEXT,
          cancel_reason TEXT,
          updated_at    TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_order_created ON "order"(created_at);
        CREATE INDEX IF NOT EXISTS ix_order_status ON "order"(status);
        CREATE INDEX IF NOT EXISTS ix_order_table ON "order"(table_no);
        -- 订单管理页主查询是"按日期区间 + 状态过滤 + 按 id 倒序"，复合索引让它走索引
        CREATE INDEX IF NOT EXISTS ix_order_created_status ON "order"(created_at, status);
        CREATE INDEX IF NOT EXISTS ix_order_status_created ON "order"(status, created_at);

        -- 订单明细：追加式留痕模型（原始行 / 加菜行 / 退菜行），不改写历史行
        CREATE TABLE IF NOT EXISTS order_item (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id           INTEGER NOT NULL REFERENCES "order"(id) ON DELETE CASCADE,
          dish_id            INTEGER REFERENCES dish(id),
          dish_name          TEXT    NOT NULL,              -- 快照
          category_id        INTEGER,
          category_name      TEXT,                          -- 快照
          price_cent         INTEGER NOT NULL,
          qty                INTEGER NOT NULL DEFAULT 1,     -- 原始行份数；加菜/退菜行为 0
          amount_cent        INTEGER NOT NULL,
          unit               TEXT    NOT NULL DEFAULT '份',  -- 下单时的单位快照（斤/份）
          remark             TEXT,                          -- 菜品备注（少辣 / 免葱）
          print_kitchen      INTEGER NOT NULL DEFAULT 1 CHECK (print_kitchen IN (0, 1)),
          kitchen_printer_id INTEGER,
          printed_qty        INTEGER NOT NULL DEFAULT 0,     -- 已派发份数（含失败也记，避免重复轰炸厨房）
          change_type        TEXT    NOT NULL DEFAULT 'NORMAL'
                                     CHECK (change_type IN ('NORMAL', 'ADD', 'VOID')),
          change_qty         INTEGER NOT NULL DEFAULT 0,     -- ADD=本次加几份；VOID=本次退几份
          seq                INTEGER NOT NULL DEFAULT 0,     -- 展示顺序：临时菜品用负数置顶
          is_custom          INTEGER NOT NULL DEFAULT 0 CHECK (is_custom IN (0, 1)),
          ref_item_id        INTEGER REFERENCES order_item(id), -- 退菜行指向被退的那一行
          change_printed     INTEGER NOT NULL DEFAULT 0 CHECK (change_printed IN (0, 1)),
          changed_by         INTEGER REFERENCES operator(id),
          changed_at         TEXT,
          printed_ticket_id  INTEGER,                        -- 归属的厨房工单
          slip_printed       INTEGER NOT NULL DEFAULT 0 CHECK (slip_printed IN (0, 1)),
          created_at         TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_item_order ON order_item(order_id);
        CREATE INDEX IF NOT EXISTS ix_item_change_type ON order_item(order_id, change_type);
        -- 退菜追溯：按"被退的行"反查有哪些退菜记录
        CREATE INDEX IF NOT EXISTS ix_item_ref ON order_item(ref_item_id);

        -- ═══════════════════════════ 支付 ═══════════════════════════

        CREATE TABLE IF NOT EXISTS pay_transaction (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id       INTEGER NOT NULL REFERENCES "order"(id),
          pay_no         TEXT    NOT NULL UNIQUE,           -- 本地支付流水号
          method         TEXT    NOT NULL
                                 CHECK (method IN ('CASH', 'WX_MICROPAY')),
          amount_cent    INTEGER NOT NULL,
          status         TEXT    NOT NULL DEFAULT 'INIT'
                                 CHECK (status IN ('INIT', 'WAITING', 'SUCCESS', 'FAIL', 'TIMEOUT', 'REVERSED')),
          out_trade_no   TEXT,                              -- 微信商户订单号
          transaction_id TEXT,                              -- 微信支付订单号
          trade_type     TEXT,                              -- MICROPAY
          code_url       TEXT,
          trade_state    TEXT,                              -- SUCCESS/USERPAYING/NOTPAY/PAYERROR/CLOSED/REVOKED
          err_code       TEXT,
          err_code_des   TEXT,
          auth_code_tail TEXT,                              -- 付款码只留后 4 位
          operator_id    INTEGER REFERENCES operator(id),
          confirmed_by   INTEGER REFERENCES operator(id),
          created_at     TEXT    NOT NULL,
          finished_at    TEXT,
          updated_at     TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_tx_order ON pay_transaction(order_id);
        CREATE INDEX IF NOT EXISTS ix_tx_out_trade_no ON pay_transaction(out_trade_no);
        CREATE INDEX IF NOT EXISTS ix_tx_status ON pay_transaction(status);

        -- 微信接口请求/响应留痕：45 秒超时的争议、对账，靠它作为唯一证据
        CREATE TABLE IF NOT EXISTS pay_log (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          transaction_id INTEGER REFERENCES pay_transaction(id),
          out_trade_no   TEXT,
          api            TEXT    NOT NULL,                  -- micropay | orderquery | reverse | unifiedorder
          request_xml    TEXT,
          response_xml   TEXT,
          http_status    INTEGER,
          cost_ms        INTEGER,
          ok             INTEGER CHECK (ok IS NULL OR ok IN (0, 1)),
          err_code       TEXT,
          created_at     TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_paylog_tx ON pay_log(transaction_id);
        CREATE INDEX IF NOT EXISTS ix_paylog_out ON pay_log(out_trade_no);

        -- ═══════════════════════════ 打印 ═══════════════════════════

        CREATE TABLE IF NOT EXISTS print_log (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER REFERENCES "order"(id),
          job_type     TEXT    NOT NULL
                               CHECK (job_type IN ('receipt', 'kitchen', 'slip')),
          printer_id   INTEGER REFERENCES printer(id),
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER,
          status       TEXT    NOT NULL CHECK (status IN ('SUCCESS', 'FAIL')),
          err_msg      TEXT,
          operator_id  INTEGER REFERENCES operator(id),
          created_at   TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_printlog_order ON print_log(order_id);
        CREATE INDEX IF NOT EXISTS ix_printlog_created ON print_log(created_at);

        -- 厨房工单：每生成一张单落一行；补打以工单为单位，语义明确且不改业务数据
        CREATE TABLE IF NOT EXISTS print_ticket (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER NOT NULL REFERENCES "order"(id),
          ticket_no    TEXT    NOT NULL UNIQUE,
          ticket_type  TEXT    NOT NULL CHECK (ticket_type IN ('NORMAL', 'ADD', 'VOID')),
          printer_id   INTEGER REFERENCES printer(id),
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER NOT NULL DEFAULT 0,
          items_json   TEXT    NOT NULL DEFAULT '[]',       -- 菜品快照，补打时直接用它重排
          content      TEXT,                                -- 文本快照，无打印机时供系统打印兜底
          print_mode   TEXT    NOT NULL DEFAULT 'AUTO'
                               CHECK (print_mode IN ('AUTO', 'MANUAL', 'REPRINT')),
          status       TEXT    NOT NULL DEFAULT 'PENDING'
                               CHECK (status IN ('PENDING', 'SUCCESS', 'FAIL')),
          err_msg      TEXT,
          operator_id  INTEGER REFERENCES operator(id),
          created_at   TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_ticket_order ON print_ticket(order_id, id);
        CREATE INDEX IF NOT EXISTS ix_ticket_status ON print_ticket(status);

        -- ═══════════════════════════ 系统 ═══════════════════════════

        -- 键值设置：界面偏好、桌台图以外的杂项配置都放这里（值是 JSON 或纯文本）
        CREATE TABLE IF NOT EXISTS setting (
          key        TEXT PRIMARY KEY,
          value      TEXT,
          updated_at TEXT
        );

        -- 单号流水：按营业日累计序号，保证单号不重复（不用"查当天最大单号 +1"）
        CREATE TABLE IF NOT EXISTS order_seq (
          biz_date TEXT PRIMARY KEY,
          seq      INTEGER NOT NULL DEFAULT 0
        );
        """;
}

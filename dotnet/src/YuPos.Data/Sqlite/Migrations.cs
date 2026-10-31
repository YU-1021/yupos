namespace YuPos.Data.Sqlite;

/// <summary>
/// 一条数据库迁移。
/// </summary>
/// <param name="Version">版本号，对应旧版的 <c>PRAGMA user_version</c></param>
/// <param name="Name">可读名称，只用于日志</param>
/// <param name="Sql">要执行的 SQL（可含多条语句）</param>
internal sealed record Migration(int Version, string Name, string Sql);

/// <summary>
/// 建表与升级脚本。
///
/// <para>
/// <b>这里的 SQL 是从旧版 Node 的 <c>src/main/db/migrations.js</c> 逐字照搬的，不要"顺手美化"。</b>
/// 原因：SQLite 会把 <c>CREATE TABLE</c> 的原始文本存进 <c>sqlite_master</c>，
/// 而版本 2/3/5 用的是 <c>ALTER TABLE ADD COLUMN</c> —— 表结构的最终形态是
/// "建表文本 + 追加的列"拼接出来的。改动空白或列顺序，虽然功能等价，
/// 却会让"新旧库结构比对"这种最有价值的验收手段失去意义。
/// </para>
///
/// <para>
/// 另一个必须照搬的点：**版本号用 <c>PRAGMA user_version</c>**，旧版没有独立的版本表。
/// 现场的库可能是 v3 或 v5，C# 版必须能把它们按同样的步骤升到 v6，不能另起一套。
/// </para>
///
/// <para>约定（与旧版一致，务必保持）：</para>
/// <list type="bullet">
///   <item>金额一律 INTEGER，单位「分」，对齐微信 <c>total_fee</c>；</item>
///   <item>时间一律 TEXT，本地时间 <c>YYYY-MM-DD HH:mm:ss</c>，便于按日期区间做字符串比较；</item>
///   <item>明细保存菜品名/分类名快照，避免改名后历史小票失真。</item>
/// </list>
/// </summary>
internal static class Migrations
{
    /// <summary>最新版本号（对应旧版的 6 个迁移）</summary>
    public const int LatestVersion = 6;

    public static readonly IReadOnlyList<Migration> All =
    [
        new(1, "init", M001Init),
        new(2, "item-change-tracking", M002ItemChange),
        new(3, "print-ticket", M003PrintTicket),
        new(4, "fix-non-print-flag", M004FixNonPrintFlag),
        new(5, "slip-printed", M005SlipPrinted),
        new(6, "order-query-index", M006OrderIndex)
    ];

    private const string M001Init =
        """
        -- ─────────────────────────── 基础资料 ───────────────────────────
        CREATE TABLE IF NOT EXISTS category (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          name         TEXT    NOT NULL UNIQUE,
          sort_no      INTEGER NOT NULL DEFAULT 0,
          is_enabled   INTEGER NOT NULL DEFAULT 1,
          created_at   TEXT    NOT NULL,
          updated_at   TEXT
        );

        CREATE TABLE IF NOT EXISTS printer (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          name         TEXT    NOT NULL,              -- Windows 打印机名
          usage        TEXT    NOT NULL DEFAULT 'kitchen', -- receipt | kitchen
          paper_cols   INTEGER NOT NULL DEFAULT 32,   -- 58mm=32 / 80mm=48
          cut_mode     INTEGER NOT NULL DEFAULT 0,    -- 0 全切 1 半切
          is_default   INTEGER NOT NULL DEFAULT 0,
          is_enabled   INTEGER NOT NULL DEFAULT 1,
          remark       TEXT,
          created_at   TEXT    NOT NULL,
          updated_at   TEXT
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ux_printer_name_usage ON printer(name, usage);

        CREATE TABLE IF NOT EXISTS dish (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          category_id        INTEGER NOT NULL REFERENCES category(id),
          name               TEXT    NOT NULL,
          code               TEXT,                    -- 助记码 / 条码，供扫码枪查菜
          price_cent         INTEGER NOT NULL,        -- 售价（分）
          unit               TEXT    NOT NULL DEFAULT '份',
          print_kitchen      INTEGER NOT NULL DEFAULT 1,  -- 是否参与厨房打印
          kitchen_printer_id INTEGER REFERENCES printer(id), -- 指定厨房打印机（空=按分类兜底）
          is_enabled         INTEGER NOT NULL DEFAULT 1,
          sort_no            INTEGER NOT NULL DEFAULT 0,
          remark             TEXT,
          created_at         TEXT    NOT NULL,
          updated_at         TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_dish_category ON dish(category_id);
        CREATE INDEX IF NOT EXISTS ix_dish_code ON dish(code);
        CREATE INDEX IF NOT EXISTS ix_dish_name ON dish(name);
        -- 同一分类下不允许同名菜品（POS 上同名菜无法区分，必须拦截）
        CREATE UNIQUE INDEX IF NOT EXISTS ux_dish_name_category ON dish(name, category_id);

        -- 分类 → 厨房打印机 兜底映射（一个分类可映射多台，实现一菜多打）
        CREATE TABLE IF NOT EXISTS category_printer (
          category_id INTEGER NOT NULL REFERENCES category(id) ON DELETE CASCADE,
          printer_id  INTEGER NOT NULL REFERENCES printer(id)  ON DELETE CASCADE,
          PRIMARY KEY (category_id, printer_id)
        );

        CREATE TABLE IF NOT EXISTS operator (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          name          TEXT    NOT NULL UNIQUE,
          pwd_hash      TEXT,
          role          TEXT    NOT NULL DEFAULT 'cashier',  -- cashier | manager
          is_enabled    INTEGER NOT NULL DEFAULT 1,
          last_login_at TEXT,
          created_at    TEXT    NOT NULL,
          updated_at    TEXT
        );

        -- ─────────────────────────── 订单 ───────────────────────────
        CREATE TABLE IF NOT EXISTS "order" (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          order_no      TEXT    NOT NULL UNIQUE,     -- 本地单号，同时作为微信 out_trade_no
          table_no      TEXT,                        -- 桌号 / 牌号
          people_count  INTEGER NOT NULL DEFAULT 0,
          total_cent    INTEGER NOT NULL DEFAULT 0,  -- 应收
          paid_cent     INTEGER NOT NULL DEFAULT 0,  -- 实收
          status        TEXT    NOT NULL DEFAULT 'PENDING', -- PENDING/PAID/MAKING/DONE/CANCELLED
          pay_method    TEXT,                        -- CASH | WX_MICROPAY（静态码已移除；历史行可能仍是旧值）
          operator_id   INTEGER REFERENCES operator(id),
          confirmed_by  INTEGER REFERENCES operator(id),  -- 历史字段：曾用于静态码人工确认
          remark        TEXT,
          created_at    TEXT    NOT NULL,
          paid_at       TEXT,
          done_at       TEXT,
          cancelled_at  TEXT,
          cancel_reason TEXT,
          updated_at    TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_order_created ON "order"(created_at);
        CREATE INDEX IF NOT EXISTS ix_order_status ON "order"(status);
        CREATE INDEX IF NOT EXISTS ix_order_table ON "order"(table_no);

        CREATE TABLE IF NOT EXISTS order_item (
          id                 INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id           INTEGER NOT NULL REFERENCES "order"(id) ON DELETE CASCADE,
          dish_id            INTEGER REFERENCES dish(id),
          dish_name          TEXT    NOT NULL,       -- 快照
          category_id        INTEGER,
          category_name      TEXT,                   -- 快照
          price_cent         INTEGER NOT NULL,
          qty                INTEGER NOT NULL DEFAULT 1,
          amount_cent        INTEGER NOT NULL,
          remark             TEXT,                   -- 菜品备注（少辣 / 免葱）
          print_kitchen      INTEGER NOT NULL DEFAULT 1,
          kitchen_printer_id INTEGER,
          printed_qty        INTEGER NOT NULL DEFAULT 0, -- 已打数量，支持加菜只打增量
          created_at         TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_item_order ON order_item(order_id);

        -- ─────────────────────────── 支付 ───────────────────────────
        CREATE TABLE IF NOT EXISTS pay_transaction (
          id             INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id       INTEGER NOT NULL REFERENCES "order"(id),
          pay_no         TEXT    NOT NULL UNIQUE,    -- 本地支付流水号
          method         TEXT    NOT NULL,           -- CASH | WX_MICROPAY（静态码已移除；历史行可能仍是旧值）
          amount_cent    INTEGER NOT NULL,
          status         TEXT    NOT NULL DEFAULT 'INIT',
                         -- INIT / WAITING / SUCCESS / FAIL / TIMEOUT / REVERSED
          out_trade_no   TEXT,                       -- 微信商户订单号
          transaction_id TEXT,                       -- 微信支付订单号
          trade_type     TEXT,                       -- MICROPAY | NATIVE
          code_url       TEXT,                       -- NATIVE 返回的二维码链接
          trade_state    TEXT,                       -- SUCCESS/USERPAYING/NOTPAY/PAYERROR/CLOSED/REVOKED
          err_code       TEXT,
          err_code_des   TEXT,
          auth_code_tail TEXT,                       -- 付款码仅保留后 4 位
          operator_id    INTEGER REFERENCES operator(id),
          confirmed_by   INTEGER REFERENCES operator(id),
          created_at     TEXT    NOT NULL,
          finished_at    TEXT,
          updated_at     TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_tx_order ON pay_transaction(order_id);
        CREATE INDEX IF NOT EXISTS ix_tx_out_trade_no ON pay_transaction(out_trade_no);
        CREATE INDEX IF NOT EXISTS ix_tx_status ON pay_transaction(status);

        -- 微信接口请求/响应留痕：45s 超时争议、对账时的唯一证据
        CREATE TABLE IF NOT EXISTS pay_log (
          id            INTEGER PRIMARY KEY AUTOINCREMENT,
          transaction_id INTEGER,
          out_trade_no  TEXT,
          api           TEXT    NOT NULL,            -- micropay | orderquery | reverse | unifiedorder
          request_xml   TEXT,
          response_xml  TEXT,
          http_status   INTEGER,
          cost_ms       INTEGER,
          ok            INTEGER,
          err_code      TEXT,
          created_at    TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_paylog_tx ON pay_log(transaction_id);
        CREATE INDEX IF NOT EXISTS ix_paylog_out ON pay_log(out_trade_no);

        -- ─────────────────────────── 打印 ───────────────────────────
        CREATE TABLE IF NOT EXISTS print_log (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER NOT NULL,
          job_type     TEXT    NOT NULL,             -- receipt | kitchen
          printer_id   INTEGER,
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER,
          status       TEXT    NOT NULL,             -- SUCCESS | FAIL
          err_msg      TEXT,
          operator_id  INTEGER,
          created_at   TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_printlog_order ON print_log(order_id);
        CREATE INDEX IF NOT EXISTS ix_printlog_created ON print_log(created_at);

        -- ─────────────────────────── 系统 ───────────────────────────
        CREATE TABLE IF NOT EXISTS setting (
          key        TEXT PRIMARY KEY,
          value      TEXT,
          updated_at TEXT
        );

        -- 单号流水：按日期统计已用序号
        CREATE TABLE IF NOT EXISTS order_seq (
          biz_date TEXT PRIMARY KEY,
          seq      INTEGER NOT NULL DEFAULT 0
        );
        """;

    /// <summary>
    /// 订单明细变更留痕。
    ///
    /// <para>业务背景（大排档实际场景）：</para>
    /// <list type="bullet">
    ///   <item>客人加菜后，恢复"原始单 + 加菜单"两层结构，加菜必须能被单独送进厨房；</item>
    ///   <item>客人退菜时<b>不能物理删除</b>行：厨房已经按原单出过菜，
    ///     必须留痕（谁在什么时候退了几个）并可单独出一张"退菜单"通知厨房停做；</item>
    ///   <item>临时自定义菜品（菜单里没有的菜）要排在整单第一条，方便客人一眼看到，
    ///     且不参与厨房分单（让厨房口头确认即可）。</item>
    /// </list>
    /// <para>采用 ADD COLUMN 而非重建表：现场可能已有真实订单数据，必须安全升级。</para>
    /// </summary>
    private const string M002ItemChange =
        """
        -- change_type: NORMAL 原始行 / ADD 加菜行 / VOID 退菜留痕行
        ALTER TABLE order_item ADD COLUMN change_type TEXT NOT NULL DEFAULT 'NORMAL';
        -- 变更份数：ADD=本次加了几份；VOID=本次退了几份（原 qty 保持不变）
        ALTER TABLE order_item ADD COLUMN change_qty INTEGER NOT NULL DEFAULT 0;
        -- 整单展示顺序：临时菜品用负数置顶，其余按 id 递增
        ALTER TABLE order_item ADD COLUMN seq INTEGER NOT NULL DEFAULT 0;
        -- 临时自定义菜品（手工输入名称与金额），不进厨房单
        ALTER TABLE order_item ADD COLUMN is_custom INTEGER NOT NULL DEFAULT 0;
        -- 参考行：退菜行指向被退的那一行，便于追溯是哪次加菜被退掉
        ALTER TABLE order_item ADD COLUMN ref_item_id INTEGER;
        -- 变更厨房小票是否已打印（原始行由 printed_qty 记录已打数量）
        ALTER TABLE order_item ADD COLUMN change_printed INTEGER NOT NULL DEFAULT 0;
        -- 最近一次变更的操作员与时间，满足"退菜需记录操作员"的审计要求
        ALTER TABLE order_item ADD COLUMN changed_by INTEGER;
        ALTER TABLE order_item ADD COLUMN changed_at TEXT;

        CREATE INDEX IF NOT EXISTS ix_item_change_type ON order_item(order_id, change_type);
        """;

    /// <summary>
    /// 厨房工单留痕。
    ///
    /// <para>为什么需要独立的工单表：原先只有"某行是否打印过"的布尔标记，导致补打无法做对 ——
    /// 既分不清"哪张单包含哪些菜"，也分不清"某台打印机成没成功"。
    /// 现在每生成一张厨房单就落一行工单记录（按打印机/类型拆分），
    /// 补打以工单为单位，语义明确且完全不改动业务数据。</para>
    ///
    /// <para>print_mode 区分来源：AUTO 开单/加菜/退菜时自动出单；
    /// MANUAL 收银员点"打加菜单/打退菜单"手动出单；
    /// REPRINT 对已有工单的补打（只记日志，不改归属）。</para>
    /// </summary>
    private const string M003PrintTicket =
        """
        CREATE TABLE IF NOT EXISTS print_ticket (
          id           INTEGER PRIMARY KEY AUTOINCREMENT,
          order_id     INTEGER NOT NULL,
          ticket_no    TEXT    NOT NULL UNIQUE,
          ticket_type  TEXT    NOT NULL,            -- NORMAL 首单 / ADD 加菜单 / VOID 退菜单
          printer_id   INTEGER,
          printer_name TEXT,
          paper_cols   INTEGER,
          item_count   INTEGER NOT NULL DEFAULT 0,
          items_json   TEXT    NOT NULL DEFAULT '[]', -- 菜品快照，补打时直接用它重排
          content      TEXT,                        -- 文本快照，打印机没有时供系统打印兜底
          print_mode   TEXT    NOT NULL DEFAULT 'AUTO',
          status       TEXT    NOT NULL DEFAULT 'PENDING', -- SUCCESS / FAIL
          err_msg      TEXT,
          operator_id  INTEGER,
          created_at   TEXT    NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_ticket_order ON print_ticket(order_id, id);
        CREATE INDEX IF NOT EXISTS ix_ticket_status ON print_ticket(status);

        -- 变更行归属到具体工单：用于判断"这批变更是否已经出过单"
        ALTER TABLE order_item ADD COLUMN printed_ticket_id INTEGER;
        """;

    /// <summary>
    /// 修正"不参与厨房打印"的菜品被误标为已出单。
    ///
    /// <para>起因：出单规划曾漏判 print_kitchen 字段，导致菜单里勾了
    /// 「不参与厨房打印」的菜（酒水、预包装食品等）也被算进厨房单，
    /// 且被标记 printed_qty = qty（看起来"已送到厨房"）。
    /// 现在规划已按 print_kitchen 过滤，这里把历史误标清回 0，
    /// 让"有没有送厨房"与实际一致。</para>
    /// </summary>
    private const string M004FixNonPrintFlag =
        """
        UPDATE order_item
           SET printed_qty = 0
         WHERE printed_qty <> 0
           AND change_type = 'NORMAL'
           AND IFNULL(print_kitchen, 0) = 0
           AND IFNULL(is_custom, 0) = 0;
        """;

    /// <summary>
    /// 记录"加菜单是否已打给顾客"。
    ///
    /// <para>出菜单/加菜单是给顾客与服务员核对用的（不含价格），
    /// 与厨房单是两条独立的纸张流程：厨房单送后厨，出菜单/加菜单给前台。
    /// 所以不能共用 printed_ticket_id（那是"厨房单是否已出"的标记），
    /// 单独记一个 slip_printed，避免同一批加菜反复打加菜单。</para>
    /// </summary>
    private const string M005SlipPrinted =
        """
        ALTER TABLE order_item ADD COLUMN slip_printed INTEGER NOT NULL DEFAULT 0;
        """;

    /// <summary>
    /// 为"按日期区间 + 状态"的订单查询补复合索引。
    ///
    /// <para>订单管理页的主查询是 <c>WHERE created_at &gt;= ? AND created_at &lt;= ? AND status = ?</c>
    /// （还有 ORDER BY id DESC）。单列索引只能命中其中一个条件，
    /// 订单量上千后就要做临时排序。复合索引让"按日期筛选 + 按状态过滤"直接走索引。</para>
    /// </summary>
    private const string M006OrderIndex =
        """
        CREATE INDEX IF NOT EXISTS ix_order_created_status ON "order"(created_at, status);
        CREATE INDEX IF NOT EXISTS ix_order_status_created ON "order"(status, created_at);
        """;
}

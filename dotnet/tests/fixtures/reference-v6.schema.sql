-- 由 scripts/make-db-fixture.mjs 从真实迁移结果导出，请勿手改
-- 迁移版本：PRAGMA user_version = 6
-- 生成时间：2026-10-31T12:13:20.190Z

CREATE TABLE category (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  name         TEXT    NOT NULL UNIQUE,
  sort_no      INTEGER NOT NULL DEFAULT 0,
  is_enabled   INTEGER NOT NULL DEFAULT 1,
  created_at   TEXT    NOT NULL,
  updated_at   TEXT
);
CREATE TABLE category_printer (
  category_id INTEGER NOT NULL REFERENCES category(id) ON DELETE CASCADE,
  printer_id  INTEGER NOT NULL REFERENCES printer(id)  ON DELETE CASCADE,
  PRIMARY KEY (category_id, printer_id)
);
CREATE TABLE dish (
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
CREATE TABLE operator (
  id            INTEGER PRIMARY KEY AUTOINCREMENT,
  name          TEXT    NOT NULL UNIQUE,
  pwd_hash      TEXT,
  role          TEXT    NOT NULL DEFAULT 'cashier',  -- cashier | manager
  is_enabled    INTEGER NOT NULL DEFAULT 1,
  last_login_at TEXT,
  created_at    TEXT    NOT NULL,
  updated_at    TEXT
);
CREATE TABLE "order" (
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
CREATE TABLE order_item (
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
, change_type TEXT NOT NULL DEFAULT 'NORMAL', change_qty INTEGER NOT NULL DEFAULT 0, seq INTEGER NOT NULL DEFAULT 0, is_custom INTEGER NOT NULL DEFAULT 0, ref_item_id INTEGER, change_printed INTEGER NOT NULL DEFAULT 0, changed_by INTEGER, changed_at TEXT, printed_ticket_id INTEGER, slip_printed INTEGER NOT NULL DEFAULT 0);
CREATE TABLE order_seq (
  biz_date TEXT PRIMARY KEY,
  seq      INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE pay_log (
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
CREATE TABLE pay_transaction (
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
CREATE TABLE print_log (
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
CREATE TABLE print_ticket (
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
CREATE TABLE printer (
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
CREATE TABLE setting (
  key        TEXT PRIMARY KEY,
  value      TEXT,
  updated_at TEXT
);
CREATE INDEX ix_dish_category ON dish(category_id);
CREATE INDEX ix_dish_code ON dish(code);
CREATE INDEX ix_dish_name ON dish(name);
CREATE INDEX ix_item_change_type ON order_item(order_id, change_type);
CREATE INDEX ix_item_order ON order_item(order_id);
CREATE INDEX ix_order_created ON "order"(created_at);
CREATE INDEX ix_order_created_status ON "order"(created_at, status);
CREATE INDEX ix_order_status ON "order"(status);
CREATE INDEX ix_order_status_created ON "order"(status, created_at);
CREATE INDEX ix_order_table ON "order"(table_no);
CREATE INDEX ix_paylog_out ON pay_log(out_trade_no);
CREATE INDEX ix_paylog_tx ON pay_log(transaction_id);
CREATE INDEX ix_printlog_created ON print_log(created_at);
CREATE INDEX ix_printlog_order ON print_log(order_id);
CREATE INDEX ix_ticket_order ON print_ticket(order_id, id);
CREATE INDEX ix_ticket_status ON print_ticket(status);
CREATE INDEX ix_tx_order ON pay_transaction(order_id);
CREATE INDEX ix_tx_out_trade_no ON pay_transaction(out_trade_no);
CREATE INDEX ix_tx_status ON pay_transaction(status);
CREATE UNIQUE INDEX ux_dish_name_category ON dish(name, category_id);
CREATE UNIQUE INDEX ux_printer_name_usage ON printer(name, usage);

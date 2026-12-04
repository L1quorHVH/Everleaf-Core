PRAGMA journal_mode = WAL;
PRAGMA foreign_keys = ON;

-- ── 元信息 ──────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS meta (
  key TEXT PRIMARY KEY, value TEXT NOT NULL
);
INSERT OR IGNORE INTO meta(key,value) VALUES ('schema_version','2');

-- ── 系列 ────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS series (
  id TEXT PRIMARY KEY,
  name TEXT NOT NULL,
  ord TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  deleted_at INTEGER
);

-- ── 文档 ────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS docs (
  id TEXT PRIMARY KEY,
  series_id TEXT REFERENCES series(id) ON DELETE SET NULL,
  ord TEXT NOT NULL DEFAULT 'a0',
  title TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  style_pack TEXT,
  meta_json TEXT,
  deleted_at INTEGER
);
CREATE INDEX IF NOT EXISTS ix_docs_series_ord ON docs(series_id, ord);

-- ── 块（当前状态）───────────────────────────────────────
CREATE TABLE IF NOT EXISTS blocks (
  id TEXT PRIMARY KEY,
  doc_id TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
  parent_id TEXT REFERENCES blocks(id) ON DELETE CASCADE,
  ord TEXT NOT NULL,
  kind TEXT NOT NULL,
  body TEXT NOT NULL DEFAULT '{"v":1,"spans":[]}',
  format TEXT NOT NULL DEFAULT 'ast',
  body_hash TEXT NOT NULL DEFAULT '',
  plain TEXT NOT NULL DEFAULT '',
  summary TEXT,
  beats_json TEXT,
  attrs_json TEXT,
  state TEXT NOT NULL DEFAULT 'draft',
  word_count INTEGER NOT NULL DEFAULT 0,
  char_count INTEGER NOT NULL DEFAULT 0,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  deleted_at INTEGER
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_blocks_sibling_ord
  ON blocks(doc_id, IFNULL(parent_id,''), ord) WHERE deleted_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_blocks_doc_parent ON blocks(doc_id, parent_id, ord);

-- ── 块级版本表（per-block MVCC）────────────────────────
CREATE TABLE IF NOT EXISTS block_versions (
  block_id   TEXT NOT NULL,
  doc_id     TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
  seq        INTEGER NOT NULL,
  parent_id  TEXT,
  ord        TEXT NOT NULL,
  kind       TEXT NOT NULL,
  body_hash  TEXT NOT NULL,
  summary    TEXT,
  beats_json TEXT,
  attrs_json TEXT,
  state      TEXT NOT NULL,
  deleted_at INTEGER,
  ts         INTEGER NOT NULL,
  PRIMARY KEY (block_id, seq)
);
CREATE INDEX IF NOT EXISTS ix_bv_doc_seq ON block_versions(doc_id, seq);

-- ── 操作日志（只追加）───────────────────────────────────
CREATE TABLE IF NOT EXISTS ops (
  seq INTEGER PRIMARY KEY AUTOINCREMENT,
  doc_id TEXT NOT NULL,
  ts INTEGER NOT NULL,
  kind TEXT NOT NULL,
  block_id TEXT,
  payload TEXT NOT NULL,
  session_id TEXT
);
CREATE INDEX IF NOT EXISTS ix_ops_doc_ts ON ops(doc_id, ts);
CREATE INDEX IF NOT EXISTS ix_ops_doc_seq ON ops(doc_id, seq);

-- ── 命名版本 ────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS versions (
  id TEXT PRIMARY KEY,
  doc_id TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
  created_at INTEGER NOT NULL,
  seq INTEGER NOT NULL,
  label TEXT NOT NULL,
  auto INTEGER NOT NULL DEFAULT 0,
  word_count INTEGER NOT NULL,
  delta_words INTEGER NOT NULL DEFAULT 0,
  note TEXT
);
CREATE INDEX IF NOT EXISTS ix_versions_doc_time ON versions(doc_id, created_at DESC);

-- ── 快照（可选缓存，可删除重建）────────────────────────
CREATE TABLE IF NOT EXISTS snapshots (
  id TEXT PRIMARY KEY,
  doc_id TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
  created_at INTEGER NOT NULL,
  seq INTEGER NOT NULL,
  blocks_json BLOB NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_snapshots_doc_seq ON snapshots(doc_id, seq DESC);

-- ── 每日写作统计（C-15「今日字数」的持久化）───────────
CREATE TABLE IF NOT EXISTS daily_stats (
  doc_id      TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
  date        TEXT NOT NULL,              -- 本地时区 'YYYY-MM-DD'
  start_count INTEGER NOT NULL,           -- 当日首次输入时的全书字数
  end_count   INTEGER NOT NULL,           -- 最后一次落盘时的全书字数
  typed       INTEGER NOT NULL DEFAULT 0, -- 累计新增字符（用于"努力程度"）
  pasted      INTEGER NOT NULL DEFAULT 0, -- 其中来自粘贴的字符（TBD-09）
  updated_at  INTEGER NOT NULL,
  PRIMARY KEY (doc_id, date)
);

-- ── 内容寻址存储 ────────────────────────────────────────
CREATE TABLE IF NOT EXISTS blobs (
  hash TEXT PRIMARY KEY,
  zdata BLOB NOT NULL,
  raw_len INTEGER NOT NULL,
  ref_count INTEGER NOT NULL DEFAULT 0,     -- 按引用行计数（C-32）
  created_at INTEGER NOT NULL
);

-- ── 全文检索：两列（正文 + 摘要）───────────────────────
CREATE VIRTUAL TABLE IF NOT EXISTS blocks_fts USING fts5(
  plain, summary, content='blocks', content_rowid='rowid', tokenize='trigram'
);

CREATE TRIGGER IF NOT EXISTS trg_blocks_ai AFTER INSERT ON blocks BEGIN
  INSERT INTO blocks_fts(rowid, plain, summary) VALUES (new.rowid, new.plain, new.summary);
END;

CREATE TRIGGER IF NOT EXISTS trg_blocks_ad AFTER DELETE ON blocks BEGIN
  INSERT INTO blocks_fts(blocks_fts, rowid, plain, summary)
    VALUES ('delete', old.rowid, old.plain, old.summary);
END;

CREATE TRIGGER IF NOT EXISTS trg_blocks_au AFTER UPDATE OF plain, summary ON blocks BEGIN
  INSERT INTO blocks_fts(blocks_fts, rowid, plain, summary)
    VALUES ('delete', old.rowid, old.plain, old.summary);
  INSERT INTO blocks_fts(rowid, plain, summary) VALUES (new.rowid, new.plain, new.summary);
END;

CREATE TRIGGER IF NOT EXISTS trg_ops_no_update BEFORE UPDATE ON ops
BEGIN SELECT RAISE(ABORT, 'ops is append-only (INV-01)'); END;

CREATE TRIGGER IF NOT EXISTS trg_ops_no_delete BEFORE DELETE ON ops
BEGIN SELECT RAISE(ABORT, 'ops is append-only (INV-01)'); END;

CREATE TRIGGER IF NOT EXISTS trg_bv_no_update BEFORE UPDATE ON block_versions
BEGIN SELECT RAISE(ABORT, 'block_versions is append-only (C-13)'); END;

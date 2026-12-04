using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;
using ZstdSharp;

if (args is ["--chapter-crash-worker", var crashDatabase])
{
    ChapterChecks.SaveAndWait(crashDatabase);
    return;
}
if (args.Length >= 2 && args[0] is "--backup-wal-worker" or "--backup-restore-worker")
{
    BackupChecks.RunWorker(args[0], args[1], args.ElementAtOrDefault(2));
    return;
}

var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}
void Reject<T>(Action action, string message) where T : Exception
{
    try { action(); } catch (T) { checks++; return; }
    throw new InvalidOperationException(message);
}
var directory = Path.GetFullPath(Path.Combine("artifacts", "p1-checks", EntityIds.New()));
Directory.CreateDirectory(directory);
var path = Path.Combine(directory, "data.db");
SqliteConnection Open(string database = "")
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = database.Length == 0 ? path : database, ForeignKeys = true, Pooling = false
    }.ToString());
    connection.Open();
    return connection;
}
object? Sql(string sql, params (string Name, object? Value)[] values)
{
    using var connection = Open();
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    return command.ExecuteScalar();
}
long RefCount(string hash) => Convert.ToInt64(Sql("SELECT ref_count FROM blobs WHERE hash=$hash", ("$hash", hash)));
void CheckReferences()
{
    Check(Convert.ToInt64(Sql("""
        SELECT COUNT(*) FROM blobs z WHERE z.ref_count !=
          (SELECT COUNT(*) FROM blocks b WHERE b.body_hash=z.hash) + (SELECT COUNT(*) FROM block_versions v WHERE v.body_hash=z.hash)
        """)) == 0, "块行与逐行历史引用数必须相等");
}
string Fingerprint()
{
    using var connection = Open();
    var values = new List<string>();
    foreach (var table in new[] { "docs", "blocks", "blobs", "ops", "block_versions" })
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {table} ORDER BY rowid"; // 表名为检查程序封闭常量。
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            values.Add(JsonSerializer.Serialize(row.Select(value => value is DBNull ? null : value)));
        }
    }
    return string.Join('\n', values);
}

var service = new ManuscriptService(path);
Check(!service.IsReadOnly && service.StartupWarnings.IsEmpty, "新库应可写且无修正告警");
Check((string?)Sql("PRAGMA journal_mode") == "wal", "必须启用 WAL");
Check(Convert.ToInt64(Sql("PRAGMA foreign_keys")) == 1, "连接必须启用外键");
Check((string?)Sql("SELECT value FROM meta WHERE key='schema_version'") == "2", "数据库版本必须匹配手册");
Check(Convert.ToInt64(Sql("SELECT COUNT(*) FROM sqlite_master WHERE name IN ('blocks_fts','trg_ops_no_update','trg_ops_no_delete','trg_bv_no_update','daily_stats','snapshots','series')")) == 7, "必须使用完整 DDL");
var docA = service.CreateDocument("作品 A");
var docB = service.CreateDocument("作品 B");
var chapterA = service.AddBlock(docA.Id, null, "a0", new(BlockKind.Chapter, BlockBody.FromText("第一章")));
var chapterB = service.AddBlock(docB.Id, null, "a0", new(BlockKind.Chapter, BlockBody.FromText("另一章")));
var originalBody = new BlockBody([new TextSpan("我来到"), new RubySpan("归墟", "guixu"), new CommentSpan("c1", "仅批注"), new BreakSpan(), new TextSpan("Hello123！")]);
var block = service.AddBlock(docA.Id, chapterA.Id, "a0", new(BlockKind.Paragraph, originalBody));
var first = block;
Check(RefCount(block.Body.Hash) == 2, "首次保存必须有块行与版本行两份引用");
var other = service.AddBlock(docB.Id, chapterB.Id, "a0", new(BlockKind.Paragraph, originalBody));
Check(RefCount(block.Body.Hash) == 4, "同内容跨作品应复用 blob 并逐行计数");
Check(service.ReadCurrent(docA.Id).All(b => b.DocumentId == docA.Id), "当前读取不得跨作品");
Check(service.ReadAt(docA.Id, other.Sequence).All(b => b.DocumentId == docA.Id), "历史读取不得跨作品");
Check(service.ReadAt(docA.Id, first.Sequence - 1).All(b => b.Id != first.Id), "创建前不得出现新块");
Reject<KeyNotFoundException>(() => service.UpdateBlock(docB.Id, block.Id, block.Sequence, new(BlockKind.Paragraph, BlockBody.FromText("串稿"))), "不得跨作品修改块");
Reject<KeyNotFoundException>(() => service.AddBlock(docA.Id, chapterB.Id, "a1", new(BlockKind.Paragraph, BlockBody.FromText("串父级"))), "父块不得跨作品");
for (var i = 0; i < 5; i++)
{
    var old = block;
    block = service.UpdateBlock(docA.Id, block.Id, block.Sequence, new(BlockKind.Paragraph, BlockBody.FromText($"第{i}次修改，正文😀")));
    Check(service.ReadAt(docA.Id, old.Sequence).Single(b => b.Id == block.Id).Body == old.Body, "修改后旧正文必须仍可读取");
    Check(RefCount(old.Body.Hash) >= 1, "旧 blob 不得因正文变化而归零");
    CheckReferences();
}
var noChange = service.UpdateBlock(docA.Id, block.Id, block.Sequence, new(BlockKind.Paragraph, BlockBody.Parse(block.Body.Json)));
Check(noChange.Sequence == block.Sequence, "相同状态不得制造空历史");
Reject<StaleBlockException>(() => service.UpdateBlock(docA.Id, block.Id, first.Sequence, new(BlockKind.Paragraph, BlockBody.FromText("陈旧保存"))), "旧保存请求必须拒绝");

var beforeMetadata = chapterA;
chapterA = service.UpdateBlock(docA.Id, chapterA.Id, chapterA.Sequence, new(BlockKind.Chapter, BlockBody.FromText("第一章"),
    "摘要", ImmutableArray.Create("开场", "转折"), new BlockAttributes(Align: "center", PageBreakBefore: true), BlockStatus.Revised));
Check(chapterA.Body == beforeMetadata.Body && RefCount(chapterA.Body.Hash) == 3, "只改元数据也必须产生完整历史与引用");
Check(service.ReadAt(docA.Id, beforeMetadata.Sequence).Single(b => b.Id == chapterA.Id).Summary is null, "历史摘要不能读取当前摘要");
var clearedMetadata = service.UpdateBlock(docA.Id, chapterA.Id, chapterA.Sequence, new(BlockKind.Chapter, BlockBody.FromText("第一章")));
Check(clearedMetadata.Summary is null && clearedMetadata.BeatsJson is null && clearedMetadata.AttributesJson is null, "元数据必须能清空为 NULL");
chapterA = clearedMetadata;
var beforeMove = block;
block = service.MoveBlock(docA.Id, block.Id, block.Sequence, null, "a2");
Check(block.ParentId is null && block.Body == beforeMove.Body, "移动只改变结构");
Check(service.ReadAt(docA.Id, beforeMove.Sequence).Single(b => b.Id == block.Id).ParentId == chapterA.Id, "历史必须保留旧父级");
block = service.UpdateBlock(docA.Id, block.Id, block.Sequence, new(BlockKind.Note, BlockBody.Parse(block.Body.Json)));
Check(block.Id == first.Id && block.Body == beforeMove.Body, "块类型切换保留 ID、投影和字数");
Check(service.ReadAt(docA.Id, beforeMove.Sequence).Single(b => b.Id == block.Id).Kind == BlockKind.Paragraph, "历史必须保留旧块类型");
CheckReferences();

var beforeDelete = block;
var refsBeforeDelete = RefCount(block.Body.Hash);
block = service.DeleteBlock(docA.Id, block.Id, block.Sequence);
Check(RefCount(block.Body.Hash) == refsBeforeDelete + 1, "软删除不扣减已有引用，但新增历史引用仍应加一");
Check(service.ReadCurrent(docA.Id).All(b => b.Id != block.Id), "当前视图应隐藏软删除块");
Check(service.ReadAt(docA.Id, block.Sequence).All(b => b.Id != block.Id), "删除版本点不得复活该块");
Check(service.ReadAt(docA.Id, beforeDelete.Sequence).Any(b => b.Id == block.Id), "删除前的版本点必须保留该块");
Check(service.ReadAt(docA.Id, block.Sequence, includeDeleted: true).Single(b => b.Id == block.Id).DeletedAt is not null, "历史必须记录软删除状态");
Reject<NotSupportedException>(() => service.DeleteBlock(docA.Id, chapterA.Id, chapterA.Sequence), "不提前实现整章批量删除");
CheckReferences();

// 用独立回放器解释日志，再对照每个 seq 的完整历史。避免只证明“当前行与历史行一起写错”。
foreach (var doc in new[] { docA, docB })
{
    var replay = new Dictionary<string, Dictionary<string, JsonElement>>();
    foreach (var operation in service.ReadOperations(doc.Id))
    {
        using var payloadDoc = JsonDocument.Parse(operation.Payload);
        var payload = payloadDoc.RootElement;
        var id = operation.BlockId;
        switch (operation.Kind)
        {
            case "insert": replay[id] = payload.GetProperty("block").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()); break;
            case "update":
                foreach (var delta in payload.GetProperty("delta").EnumerateObject()) replay[id][delta.Name] = delta.Value.Clone();
                Check(replay[id]["body_hash"].GetString() == payload.GetProperty("after_hash").GetString(), "update 日志应包含正文哈希变化");
                break;
            case "move": replay[id]["parent_id"] = payload.GetProperty("to_parent").Clone(); replay[id]["ord"] = payload.GetProperty("to_ord").Clone(); break;
            case "delete": replay[id]["deleted_at"] = payload.GetProperty("deleted_at").Clone(); break;
            default: throw new InvalidOperationException("出现未实现的操作类型");
        }
        foreach (var snapshot in service.ReadAt(doc.Id, operation.Sequence, includeDeleted: true))
        {
            var expected = replay[snapshot.Id];
            var actual = new Dictionary<string, object?>
            {
                ["id"] = snapshot.Id, ["doc_id"] = snapshot.DocumentId, ["parent_id"] = snapshot.ParentId, ["ord"] = snapshot.Order,
                ["kind"] = snapshot.Kind.StoredName(), ["body_hash"] = snapshot.Body.Hash, ["summary"] = snapshot.Summary,
                ["beats_json"] = snapshot.BeatsJson is null ? null : JsonSerializer.Deserialize<JsonElement>(snapshot.BeatsJson),
                ["attrs_json"] = snapshot.AttributesJson is null ? null : JsonSerializer.Deserialize<JsonElement>(snapshot.AttributesJson),
                ["state"] = snapshot.State.StoredName(), ["deleted_at"] = snapshot.DeletedAt
            };
            Check(CanonicalJson.Serialize(expected) == CanonicalJson.Serialize(actual), "日志回放必须重建所有字段，不能只重建正文");
        }
    }
}

// SQLite 触发器在真实写入阶段抛错，不在产品代码里加入“假成功/假故障”分支。
foreach (var stage in new[] { "blocks", "ops", "block_versions" })
{
    var fingerprint = Fingerprint();
    Sql($"CREATE TRIGGER fail_save BEFORE INSERT ON {stage} BEGIN SELECT RAISE(ABORT,'injected save failure'); END");
    Reject<SqliteException>(() => service.AddBlock(docA.Id, chapterA.Id, "a3", new(BlockKind.Paragraph, BlockBody.FromText($"应回滚-{stage}"))), "中途失败应向调用方报告");
    Sql("DROP TRIGGER fail_save");
    Check(Fingerprint() == fingerprint, "插入失败不能留下半份 blob、块、日志或版本");
}
var active = service.AddBlock(docA.Id, chapterA.Id, "a3", new(BlockKind.Paragraph, BlockBody.FromText("现存稿件")));
foreach (var stage in new[] { "ops", "block_versions" })
{
    var fingerprint = Fingerprint();
    Sql($"CREATE TRIGGER fail_update BEFORE INSERT ON {stage} BEGIN SELECT RAISE(ABORT,'injected update failure'); END");
    Reject<SqliteException>(() => service.UpdateBlock(docA.Id, active.Id, active.Sequence, new(BlockKind.Paragraph, BlockBody.FromText($"新稿应回滚-{stage}"))), "更新失败应报告");
    Sql("DROP TRIGGER fail_update");
    Check(Fingerprint() == fingerprint, "更新失败不能改变旧稿、引用计数或历史");
}
Reject<SqliteException>(() => service.AddBlock(docA.Id, chapterA.Id, "a3", new(BlockKind.Paragraph, BlockBody.FromText("重复位置"))), "同级 ord 冲突必须拒绝");
Reject<SqliteException>(() => Sql("UPDATE ops SET kind='bad'"), "日志应禁止 UPDATE");
Reject<SqliteException>(() => Sql("DELETE FROM ops"), "日志应禁止 DELETE");
Reject<SqliteException>(() => Sql("UPDATE block_versions SET kind='bad'"), "历史行应禁止 UPDATE");
CheckReferences();

var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => Task.Run(() =>
{
    try { service.UpdateBlock(docA.Id, active.Id, active.Sequence, new(BlockKind.Paragraph, BlockBody.FromText($"并发稿件{index}"))); return true; }
    catch (StaleBlockException) { return false; }
})));
Check(outcomes.Count(success => success) == 1, "同一版本的并发保存只能成功一次");
var reopened = new ManuscriptService(path);
Check(reopened.ReadCurrent(docB.Id).Single(b => b.Id == other.Id).Body == other.Body, "重开数据库后跨作品正文仍应正确");
Check(reopened.ReadAt(docA.Id, first.Sequence).Single(b => b.Id == first.Id).Body == first.Body, "重开后旧历史正文必须可读");
CheckReferences();
Sql("UPDATE blobs SET ref_count=999");
var reconciled = new ManuscriptService(path);
Check(reconciled.StartupWarnings.Length == 1, "启动对账修正后必须留下告警");
CheckReferences();

// 快照按“每份快照内的不同 hash”计数，同 hash 重复出现只能多计一份引用。
using (var compressor = new Compressor(3))
{
    var snapshot = CanonicalJson.Serialize(new[] { new { body_hash = first.Body.Hash }, new { body_hash = first.Body.Hash } });
    Sql("INSERT INTO snapshots(id,doc_id,created_at,seq,blocks_json) VALUES('test-snapshot',$doc,1,$seq,$data)",
        ("$doc", docA.Id), ("$seq", first.Sequence), ("$data", compressor.Wrap(Encoding.UTF8.GetBytes(snapshot)).ToArray()));
}
var refsBeforeSnapshot = RefCount(first.Body.Hash);
var withSnapshot = new ManuscriptService(path);
Check(RefCount(first.Body.Hash) == refsBeforeSnapshot + 1, "单份快照中的重复 hash 只计一次");
Check(withSnapshot.StartupWarnings.Length == 1, "快照引用修正应有记录");

Sql("UPDATE meta SET value='3' WHERE key='schema_version'");
var future = new ManuscriptService(path);
var futureFingerprint = Fingerprint();
Check(future.IsReadOnly && future.StartupWarnings.Length == 1, "较新版本库必须只读打开");
Check(future.ReadCurrent(docB.Id).Any(), "兼容表结构的较新版本库应允许阅读");
Reject<InvalidOperationException>(() => future.CreateDocument("不可写"), "只读库不得写入");
Reject<InvalidOperationException>(() => service.CreateDocument("旧连接不可写"), "已打开的旧服务也必须检查版本变化");
Check(Fingerprint() == futureFingerprint, "版本变化后不得修改正文和历史");

var foreignPath = Path.Combine(directory, "foreign.db");
using (var foreign = Open(foreignPath))
using (var command = foreign.CreateCommand()) { command.CommandText = "CREATE TABLE unrelated(value TEXT)"; command.ExecuteNonQuery(); }
Reject<InvalidDataException>(() => new ManuscriptService(foreignPath), "未知已有数据库不能被自动接管");

var oldPath = Path.Combine(directory, "old.db");
_ = new ManuscriptService(oldPath);
using (var oldConnection = Open(oldPath))
using (var command = oldConnection.CreateCommand())
{
    command.CommandText = "UPDATE meta SET value='1' WHERE key='schema_version'";
    command.ExecuteNonQuery();
}
var oldBytes = File.ReadAllBytes(oldPath);
Reject<NotSupportedException>(() => new ManuscriptService(oldPath), "未知旧版实验库不能被静默迁移");
Check(oldBytes.SequenceEqual(File.ReadAllBytes(oldPath)), "拒绝迁移时应保留旧库原字节");

var corruptPath = Path.Combine(directory, "corrupt-blob.db");
var corruptService = new ManuscriptService(corruptPath);
var corruptDoc = corruptService.CreateDocument("内容检查");
var intact = corruptService.AddBlock(corruptDoc.Id, null, "a0", new(BlockKind.Paragraph, BlockBody.FromText("当前正文独立可读")));
using (var compressor = new Compressor(3))
using (var corruptConnection = Open(corruptPath))
using (var command = corruptConnection.CreateCommand())
{
    command.CommandText = "UPDATE blobs SET zdata=$data";
    command.Parameters.AddWithValue("$data", compressor.Wrap(Encoding.UTF8.GetBytes("错误的历史内容")).ToArray());
    command.ExecuteNonQuery();
}
Check(corruptService.ReadCurrent(corruptDoc.Id).Single().Body == intact.Body, "当前正文读取应以 blocks.body 为准");
Reject<InvalidDataException>(() => corruptService.ReadAt(corruptDoc.Id, intact.Sequence), "读取历史应发现 blob 哈希/长度损坏");
using (var corruptConnection = Open(corruptPath))
using (var command = corruptConnection.CreateCommand()) { command.CommandText = "DELETE FROM blobs"; command.ExecuteNonQuery(); }
Reject<InvalidDataException>(() => new ManuscriptService(corruptPath), "引用缺失 blob 时不得自动删改历史掩盖故障");
Console.WriteLine($"PASS: {checks} storage integration checks");
await ChapterChecks.RunAsync(directory);
await AutosaveChecks.RunAsync();
await LibraryChecks.RunAsync(directory);
RichWritingChecks.Run(directory);
SearchChecks.Run(directory);
HistoryChecks.Run(directory);
ExportChecks.Run(directory);
await BackupChecks.RunAsync(directory);
await ChapterChecks.VerifyCrashRecoveryAsync(directory);
await ChapterChecks.VerifyTrialAsync(directory);
Console.WriteLine($"Isolated test databases: {directory}");

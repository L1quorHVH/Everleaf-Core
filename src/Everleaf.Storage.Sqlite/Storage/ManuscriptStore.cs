using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

/// <summary>唯一 SQL 边界。短连接、单次显式事务；不保存 UI 对象，不负责输入调度。</summary>
internal sealed partial class ManuscriptStore
{
    internal const int SchemaVersion = ManuscriptFormats.DatabaseSchema;
    internal int DatabaseVersion { get; private set; } = SchemaVersion;
    private readonly string _path;
    internal bool IsReadOnly { get; private set; }
    internal ImmutableArray<string> StartupWarnings { get; private set; } = [];

    internal ManuscriptStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("必须显式指定数据库路径。");
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        RecoverInterruptedRestore(_path);
        using var startupLease = AcquireLease(_path, exclusive: false);
        var isNew = !File.Exists(_path);
        if (!isNew)
        {
            // 在判断版本之前只读打开，未来版本库不能被 PRAGMA/建表/对账改写。
            using var probe = Connect(SqliteOpenMode.ReadOnly);
            var tables = Convert.ToInt32(Scalar(probe, null, "SELECT COUNT(*) FROM sqlite_master WHERE type='table'"));
            if (tables == 0) throw new InvalidDataException("已有数据库为空，请从备份恢复。");
            var version = ReadVersion(probe, null);
            DatabaseVersion = version;
            if (version < SchemaVersion) throw new NotSupportedException("旧版实验库需要显式迁移；本阶段不会覆盖或重建旧库。");
            if ((string?)Scalar(probe, null, "PRAGMA quick_check") != "ok")
                throw new InvalidDataException("数据库完整性检查未通过；请保留原库并从备份恢复。");
            ValidateReadableSchema(probe, version);
            IsReadOnly = version > SchemaVersion;
        }
        using var connection = Connect(IsReadOnly ? SqliteOpenMode.ReadOnly : isNew ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite);
        if (IsReadOnly)
        {
            StartupWarnings = ["数据库版本较新，已只读打开，请升级应用。"];
            return;
        }
        if (!string.Equals((string?)Scalar(connection, null, "PRAGMA journal_mode=WAL"), "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("无法启用 SQLite WAL。");
        if (isNew)
        {
            using var transaction = connection.BeginTransaction();
            using var resource = typeof(ManuscriptStore).Assembly.GetManifestResourceStream("Everleaf.Core.Storage.schema.sql")!;
            using var reader = new StreamReader(resource);
            // journal_mode 必须在事务外设置；其余附录 DDL 整体提交。
            var schema = reader.ReadToEnd().Replace("PRAGMA journal_mode = WAL;", "");
            Execute(connection, transaction, schema);
            transaction.Commit();
        }
        StartupWarnings = ReconcileReferences(connection);
    }

    private SqliteConnection Connect(SqliteOpenMode mode)
    {
        var lease = AcquireLease(_path, exclusive: false);
        try
        {
            if (File.Exists(JournalPath(_path))) throw new IOException("数据库恢复未完成，请重新打开应用。");
            var connection = OpenConnection(_path, mode);
            connection.StateChange += (_, args) => { if (args.CurrentState == System.Data.ConnectionState.Closed) lease.Dispose(); };
            return connection;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, ForeignKeys = true, Pooling = false,
            Cache = SqliteCacheMode.Private, DefaultTimeout = 5
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private SqliteConnection Connect() => Connect(IsReadOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite);

    private static int ReadVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var exists = Convert.ToInt32(Scalar(connection, transaction, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='meta'"));
        if (exists == 0) throw new InvalidDataException("现有文件没有 Everleaf schema 标识，拒绝写入。");
        var value = Scalar(connection, transaction, "SELECT value FROM meta WHERE key='schema_version'") as string;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version : throw new InvalidDataException("数据库 schema_version 无效。");
    }

    private T Write<T>(Func<SqliteConnection, SqliteTransaction, T> operation)
    {
        if (IsReadOnly) throw new InvalidOperationException("数据库已只读打开，请升级应用。");
        using var connection = Connect();
        // 默认 BEGIN IMMEDIATE，在读取旧状态之前取得写锁，避免两次保存相互覆盖。
        using var transaction = connection.BeginTransaction();
        if (ReadVersion(connection, transaction) != SchemaVersion)
            throw new InvalidOperationException("数据库版本已变化，请重新打开应用。");
        var result = operation(connection, transaction);
        transaction.Commit(); // 异常时 Dispose 自动回滚，UI 只能在本行成功返回后显示已保存。
        return result;
    }

    internal DocumentInfo CreateDocument(string title)
    {
        CanonicalJson.ValidateText(title);
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("作品名不能为空。");
        return Write((connection, transaction) =>
        {
            var id = EntityIds.New();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var last = Scalar(connection, transaction, "SELECT ord FROM docs WHERE deleted_at IS NULL ORDER BY ord COLLATE BINARY DESC LIMIT 1") as string;
            Execute(connection, transaction, "INSERT INTO docs(id,ord,title,created_at,updated_at) VALUES($id,$ord,$title,$ts,$ts)",
                ("$id", id), ("$ord", FractionalIndex.Between(last, null)), ("$title", title), ("$ts", now));
            return new DocumentInfo(id, title);
        });
    }

    internal BlockSnapshot Insert(string documentId, string? parentId, string order, BlockDraft draft)
    {
        FractionalIndex.Validate(order);
        var evaluated = draft.Evaluate();
        return Write((connection, transaction) =>
        {
            RequireDocument(connection, transaction, documentId);
            var id = EntityIds.New();
            ValidateParent(connection, transaction, documentId, id, draft.Kind, parentId);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var block = new BlockSnapshot(id, documentId, parentId, order, draft.Kind, evaluated.Body, draft.Summary,
                evaluated.Beats, evaluated.Attributes, draft.State, null, 0, now);
            EnsureBlob(connection, transaction, block.Body, now);
            WriteCurrent(connection, transaction, block, insert: true);
            AddReference(connection, transaction, block.Body.Hash, 1);
            var afterId = Scalar(connection, transaction,
                "SELECT id FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND deleted_at IS NULL AND ord<$ord COLLATE BINARY ORDER BY ord COLLATE BINARY DESC LIMIT 1",
                ("$doc", documentId), ("$parent", parentId), ("$ord", order)) as string;
            var payload = CanonicalJson.Serialize(new { block = StateFields(block), after_id = afterId });
            return AppendVersion(connection, transaction, block, "insert", payload);
        });
    }

    internal BlockSnapshot Update(string documentId, string blockId, long expectedSequence, BlockDraft draft)
    {
        var evaluated = draft.Evaluate();
        return Write((connection, transaction) =>
        {
            var old = RequireEditable(connection, transaction, documentId, blockId, expectedSequence);
            if (draft.Kind != old.Kind && (old.Kind.IsContainer() || draft.Kind.IsContainer() || old.Kind == BlockKind.Document || draft.Kind == BlockKind.Document))
                throw new ArgumentException("容器与正文块不能互相转换。");
            var updated = old with { Kind = draft.Kind, Body = evaluated.Body, Summary = draft.Summary,
                BeatsJson = evaluated.Beats, AttributesJson = evaluated.Attributes, State = draft.State };
            var delta = Delta(old, updated);
            if (delta.Count == 0) return old;
            updated = updated with { Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            EnsureBlob(connection, transaction, updated.Body, updated.Timestamp);
            WriteCurrent(connection, transaction, updated, insert: false);
            if (old.Body.Hash != updated.Body.Hash)
            {
                AddReference(connection, transaction, old.Body.Hash, -1);
                AddReference(connection, transaction, updated.Body.Hash, 1);
            }
            var payload = CanonicalJson.Serialize(new { block_id = blockId, before_hash = old.Body.Hash, after_hash = updated.Body.Hash, delta });
            return AppendVersion(connection, transaction, updated, "update", payload);
        });
    }

    internal BlockSnapshot Move(string documentId, string blockId, long expectedSequence, string? parentId, string order)
    {
        FractionalIndex.Validate(order);
        return Write((connection, transaction) =>
        {
            var old = RequireEditable(connection, transaction, documentId, blockId, expectedSequence);
            ValidateParent(connection, transaction, documentId, blockId, old.Kind, parentId);
            if (old.ParentId == parentId && old.Order == order) return old;
            var updated = old with { ParentId = parentId, Order = order, Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            WriteCurrent(connection, transaction, updated, insert: false);
            return AppendVersion(connection, transaction, updated, "move", CanonicalJson.Serialize(new
            {
                block_id = blockId, from_parent = old.ParentId, to_parent = parentId, from_ord = old.Order, to_ord = order
            }));
        });
    }

    internal BlockSnapshot SoftDelete(string documentId, string blockId, long expectedSequence) => Write((connection, transaction) =>
    {
        var old = RequireEditable(connection, transaction, documentId, blockId, expectedSequence);
        // 整卷/整章批量删除的日志策略后置；这里仅开放单叶块删除。
        if (old.Kind.IsContainer() || Convert.ToInt64(Scalar(connection, transaction, "SELECT COUNT(*) FROM blocks WHERE parent_id=$id", ("$id", blockId))) > 0)
            throw new NotSupportedException("当前只支持单叶块软删除。");
        var date = DateTimeOffset.Now;
        var now = date.ToUnixTimeMilliseconds();
        var before = old.Kind.CountsAsBody() ? CountBookWords(connection, transaction, documentId) : 0;
        var updated = old with { DeletedAt = now, Timestamp = now };
        WriteCurrent(connection, transaction, updated, insert: false);
        // 不扣减任何旧引用；AppendVersion 仍必须计入新增的那一行历史引用。
        var removed = AppendVersion(connection, transaction, updated, "delete", CanonicalJson.Serialize(new
        {
            block_id = blockId, body_hash = old.Body.Hash, deleted_at = now
        }));
        if (old.Kind.CountsAsBody()) UpdateDailyProgress(connection, transaction, documentId, DateOnly.FromDateTime(date.DateTime), before, now);
        return removed;
    });

    private static Dictionary<string, object?> StateFields(BlockSnapshot block) => new()
    {
        ["id"] = block.Id, ["doc_id"] = block.DocumentId, ["parent_id"] = block.ParentId, ["ord"] = block.Order,
        ["kind"] = block.Kind.StoredName(), ["body_hash"] = block.Body.Hash, ["summary"] = block.Summary,
        ["beats_json"] = JsonValue(block.BeatsJson), ["attrs_json"] = JsonValue(block.AttributesJson),
        ["state"] = block.State.StoredName(), ["deleted_at"] = block.DeletedAt
    };

    private static object? JsonValue(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);

    private static Dictionary<string, object?> Delta(BlockSnapshot old, BlockSnapshot updated)
    {
        var before = StateFields(old);
        var after = StateFields(updated);
        return after.Where(pair => CanonicalJson.Serialize(before[pair.Key]) != CanonicalJson.Serialize(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    private static void RequireDocument(SqliteConnection connection, SqliteTransaction? transaction, string documentId)
    {
        if (Scalar(connection, transaction, "SELECT id FROM docs WHERE id=$doc AND deleted_at IS NULL", ("$doc", documentId)) is null)
            throw new KeyNotFoundException("作品不存在或已删除。");
    }

    private static void ValidateParent(SqliteConnection connection, SqliteTransaction transaction, string documentId,
        string blockId, BlockKind kind, string? parentId)
    {
        if (kind == BlockKind.Volume && parentId is not null) throw new ArgumentException("卷必须位于作品根。");
        var visited = new HashSet<string>(StringComparer.Ordinal) { blockId };
        var cursor = parentId;
        while (cursor is not null)
        {
            if (!visited.Add(cursor)) throw new ArgumentException("块层级不能形成循环。");
            var parent = ReadBlock(connection, transaction, documentId, cursor);
            if (parent.DeletedAt is not null || !parent.Kind.IsContainer()) throw new ArgumentException("父块必须为同作品的有效卷或章。");
            if (cursor == parentId && kind == BlockKind.Chapter && parent.Kind != BlockKind.Volume)
                throw new ArgumentException("章的父块必须为卷或作品根。");
            cursor = parent.ParentId;
        }
    }

    private static BlockSnapshot RequireEditable(SqliteConnection connection, SqliteTransaction transaction,
        string documentId, string blockId, long expectedSequence)
    {
        RequireDocument(connection, transaction, documentId);
        var block = ReadBlock(connection, transaction, documentId, blockId);
        if (block.DeletedAt is not null) throw new InvalidOperationException("块已删除。");
        if (block.Sequence != expectedSequence) throw new StaleBlockException("块已被其他保存修改，请重新读取，避免覆盖新稿。");
        if (!SupportsAttributes(block.AttributesJson)) throw new NotSupportedException("块包含未知属性，请升级后编辑。");
        return block;
    }

    private static void EnsureBlob(SqliteConnection connection, SqliteTransaction transaction, BodyEvaluation body, long now)
    {
        Execute(connection, transaction, "INSERT OR IGNORE INTO blobs(hash,zdata,raw_len,ref_count,created_at) VALUES($hash,$data,$len,0,$ts)",
            ("$hash", body.Hash), ("$data", BlobCodec.Compress(body.Json)), ("$len", Encoding.UTF8.GetByteCount(body.Json)), ("$ts", now));
    }

    private static void AddReference(SqliteConnection connection, SqliteTransaction transaction, string hash, int change)
    {
        var affected = Execute(connection, transaction, "UPDATE blobs SET ref_count=ref_count+$change WHERE hash=$hash AND ref_count+$change>=0",
            ("$change", change), ("$hash", hash));
        if (affected != 1) throw new InvalidDataException("正文 blob 缺失或引用计数将变为负数。");
    }

    private static void WriteCurrent(SqliteConnection connection, SqliteTransaction transaction, BlockSnapshot block, bool insert)
    {
        var sql = insert ? """
            INSERT INTO blocks(id,doc_id,parent_id,ord,kind,body,body_hash,plain,summary,beats_json,attrs_json,state,word_count,char_count,created_at,updated_at,deleted_at)
            VALUES($id,$doc,$parent,$ord,$kind,$body,$hash,$plain,$summary,$beats,$attrs,$state,$words,$chars,$ts,$ts,$deleted)
            """ : """
            UPDATE blocks SET parent_id=$parent,ord=$ord,kind=$kind,body=$body,body_hash=$hash,plain=$plain,
              summary=$summary,beats_json=$beats,attrs_json=$attrs,state=$state,word_count=$words,char_count=$chars,updated_at=$ts,deleted_at=$deleted
            WHERE id=$id AND doc_id=$doc
            """;
        Execute(connection, transaction, sql, Fields(block));
        Execute(connection, transaction, "UPDATE docs SET updated_at=$ts WHERE id=$doc", ("$ts", block.Timestamp), ("$doc", block.DocumentId));
    }

    private static (string, object?)[] Fields(BlockSnapshot block) =>
    [
        ("$id", block.Id), ("$doc", block.DocumentId), ("$parent", block.ParentId), ("$ord", block.Order),
        ("$kind", block.Kind.StoredName()), ("$body", block.Body.Json), ("$hash", block.Body.Hash), ("$plain", block.Body.Plain),
        ("$summary", block.Summary), ("$beats", block.BeatsJson), ("$attrs", block.AttributesJson), ("$state", block.State.StoredName()),
        ("$words", block.Body.WordCount), ("$chars", block.Body.CharCount), ("$deleted", block.DeletedAt), ("$ts", block.Timestamp)
    ];

    private static BlockSnapshot AppendVersion(SqliteConnection connection, SqliteTransaction transaction, BlockSnapshot block, string kind, string payload)
    {
        var sequence = AppendOperation(connection, transaction, block, kind, payload);
        AppendVersionRow(connection, transaction, block, sequence);
        return block with { Sequence = sequence };
    }

    private static long AppendOperation(SqliteConnection connection, SqliteTransaction transaction, BlockSnapshot block, string kind, string payload)
    {
        Execute(connection, transaction, "INSERT INTO ops(doc_id,ts,kind,block_id,payload) VALUES($doc,$ts,$kind,$id,$payload)",
            ("$doc", block.DocumentId), ("$ts", block.Timestamp), ("$kind", kind), ("$id", block.Id), ("$payload", payload));
        return Convert.ToInt64(Scalar(connection, transaction, "SELECT last_insert_rowid()"));
    }

    private static void AppendVersionRow(SqliteConnection connection, SqliteTransaction transaction, BlockSnapshot block, long sequence)
    {
        Execute(connection, transaction, """
            INSERT INTO block_versions(block_id,doc_id,seq,parent_id,ord,kind,body_hash,summary,beats_json,attrs_json,state,deleted_at,ts)
            VALUES($id,$doc,$seq,$parent,$ord,$kind,$hash,$summary,$beats,$attrs,$state,$deleted,$ts)
            """, Fields(block).Append(("$seq", (object?)sequence)).ToArray());
        AddReference(connection, transaction, block.Body.Hash, 1);
    }

    private const string CurrentColumns = """
        SELECT b.id,b.doc_id,b.parent_id,b.ord,b.kind,b.body,b.body_hash,b.plain,b.summary,b.beats_json,b.attrs_json,b.state,b.word_count,b.char_count,b.deleted_at,b.updated_at,
          (SELECT MAX(v.seq) FROM block_versions v WHERE v.doc_id=b.doc_id AND v.block_id=b.id) AS seq FROM blocks b
        """;

    private static BlockSnapshot ReadBlock(SqliteConnection connection, SqliteTransaction? transaction, string documentId, string blockId)
    {
        using var command = Command(connection, transaction, CurrentColumns + " WHERE b.doc_id=$doc AND b.id=$id", ("$doc", documentId), ("$id", blockId));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCurrent(reader) : throw new KeyNotFoundException("在指定作品中找不到该块。");
    }

    private static BlockSnapshot ReadCurrent(SqliteDataReader reader)
    {
        var body = BlockBody.Parse(reader.GetString(5)).Evaluate();
        if (body.Json != reader.GetString(5) || body.Hash != reader.GetString(6) || body.Plain != reader.GetString(7) ||
            body.WordCount != reader.GetInt32(12) || body.CharCount != reader.GetInt32(13))
            throw new InvalidDataException("正文、投影、哈希或字数不一致。");
        return new(reader.GetString(0), reader.GetString(1), NullableString(reader, 2), reader.GetString(3), BlockNames.ParseKind(reader.GetString(4)),
            body, NullableString(reader, 8), NullableString(reader, 9), NullableString(reader, 10), BlockNames.ParseStatus(reader.GetString(11)),
            reader.IsDBNull(14) ? null : reader.GetInt64(14), reader.GetInt64(16), reader.GetInt64(15));
    }

    internal ImmutableArray<BlockSnapshot> ReadCurrent(string documentId, bool includeDeleted)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        RequireDocument(connection, tx, documentId);
        return ReadCurrent(connection, tx, documentId, includeDeleted);
    }

    private static ImmutableArray<BlockSnapshot> ReadCurrent(SqliteConnection connection, SqliteTransaction tx, string documentId, bool includeDeleted)
    {
        using var command = Command(connection, tx, CurrentColumns + " WHERE b.doc_id=$doc" +
            (includeDeleted ? "" : " AND b.deleted_at IS NULL") + " ORDER BY b.ord COLLATE BINARY", ("$doc", documentId));
        using var reader = command.ExecuteReader();
        var blocks = ImmutableArray.CreateBuilder<BlockSnapshot>();
        while (reader.Read()) blocks.Add(ReadCurrent(reader));
        return blocks.ToImmutable();
    }

    internal ImmutableArray<BlockSnapshot> ReadAt(string documentId, long sequence, bool includeDeleted)
    {
        if (sequence < 0) throw new ArgumentOutOfRangeException(nameof(sequence));
        using var connection = Connect();
        RequireDocument(connection, null, documentId);
        return ReadAt(connection, null, documentId, sequence, includeDeleted);
    }

    private static ImmutableArray<BlockSnapshot> ReadAt(SqliteConnection connection, SqliteTransaction? transaction,
        string documentId, long sequence, bool includeDeleted)
    {
        using var command = Command(connection, transaction, """
            SELECT v.block_id,v.doc_id,v.parent_id,v.ord,v.kind,v.body_hash,v.summary,v.beats_json,v.attrs_json,v.state,v.deleted_at,v.seq,v.ts,z.zdata,z.raw_len
            FROM block_versions v LEFT JOIN blobs z ON z.hash=v.body_hash
            WHERE v.doc_id=$doc AND v.seq=(SELECT MAX(n.seq) FROM block_versions n WHERE n.doc_id=$doc AND n.block_id=v.block_id AND n.seq<=$seq)
            """ + (includeDeleted ? "" : " AND v.deleted_at IS NULL") + " ORDER BY v.ord COLLATE BINARY", ("$doc", documentId), ("$seq", sequence));
        using var reader = command.ExecuteReader();
        var blocks = ImmutableArray.CreateBuilder<BlockSnapshot>();
        while (reader.Read())
        {
            if (reader.IsDBNull(13)) throw new InvalidDataException("历史引用的正文 blob 缺失。");
            var json = BlobCodec.ReadBody((byte[])reader[13], reader.GetInt32(14), reader.GetString(5));
            var body = BlockBody.Parse(json).Evaluate();
            if (body.Json != json) throw new InvalidDataException("历史正文不是规范化 AST。");
            blocks.Add(new(reader.GetString(0), reader.GetString(1), NullableString(reader, 2), reader.GetString(3), BlockNames.ParseKind(reader.GetString(4)),
                body, NullableString(reader, 6), NullableString(reader, 7), NullableString(reader, 8), BlockNames.ParseStatus(reader.GetString(9)),
                reader.IsDBNull(10) ? null : reader.GetInt64(10), reader.GetInt64(11), reader.GetInt64(12)));
        }
        return blocks.ToImmutable();
    }

    internal ImmutableArray<OperationInfo> ReadOperations(string documentId)
    {
        using var connection = Connect();
        RequireDocument(connection, null, documentId);
        using var command = Command(connection, null, "SELECT seq,ts,kind,block_id,payload FROM ops WHERE doc_id=$doc ORDER BY seq", ("$doc", documentId));
        using var reader = command.ExecuteReader();
        var result = ImmutableArray.CreateBuilder<OperationInfo>();
        while (reader.Read()) result.Add(new(reader.GetInt64(0), documentId, reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return result.ToImmutable();
    }

    private static ImmutableArray<string> ReconcileReferences(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        if (ReadVersion(connection, transaction) != SchemaVersion) throw new InvalidOperationException("数据库版本已变化。");
        var expected = new Dictionary<string, long>(StringComparer.Ordinal);
        void Add(string hash, long count) => expected[hash] = expected.GetValueOrDefault(hash) + count;
        using (var command = Command(connection, transaction, "SELECT body_hash,COUNT(*) FROM (SELECT body_hash FROM blocks UNION ALL SELECT body_hash FROM block_versions) GROUP BY body_hash"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) Add(reader.GetString(0), reader.GetInt64(1));
        using (var command = Command(connection, transaction, "SELECT blocks_json FROM snapshots"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                using var snapshot = JsonDocument.Parse(BlobCodec.Decompress((byte[])reader[0]));
                foreach (var hash in snapshot.RootElement.EnumerateArray().Select(block => block.GetProperty("body_hash").GetString()!).Distinct(StringComparer.Ordinal)) Add(hash, 1);
            }
        var corrections = new List<(string Hash, long Count)>();
        using (var command = Command(connection, transaction, "SELECT hash,ref_count FROM blobs"))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var hash = reader.GetString(0);
                var count = expected.GetValueOrDefault(hash);
                expected.Remove(hash);
                if (reader.GetInt64(1) != count) corrections.Add((hash, count));
            }
        if (expected.Count > 0) throw new InvalidDataException("数据库引用了缺失的正文 blob，拒绝自动修复。");
        foreach (var correction in corrections)
            Execute(connection, transaction, "UPDATE blobs SET ref_count=$count WHERE hash=$hash", ("$count", correction.Count), ("$hash", correction.Hash));
        transaction.Commit();
        return corrections.Count == 0 ? [] : [$"启动对账修正了 {corrections.Count} 条 blob 引用计数；未删除任何正文或历史。"];
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteScalar();
    }
    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object?)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }
}

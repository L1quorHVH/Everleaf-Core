using System.Collections.Immutable;
using System.Globalization;
using Everleaf.Core.Domain;
using Everleaf.Application;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    private const string VersionFields = "id,doc_id,seq,created_at,label,auto,word_count,delta_words,note";

    internal ManuscriptVersion CreateNamedVersion(string doc, string label, string? note)
    {
        label = ValidTitle(label);
        if (label.EnumerateRunes().Take(101).Count() > 100) throw new ArgumentException("版本名最多 100 个字符。");
        if (note is not null) CanonicalJson.ValidateText(note);
        return Write((connection, tx) =>
        {
            RequireDocument(connection, tx, doc);
            return RecordVersion(connection, tx, doc, label, null, note, false, DateTimeOffset.Now);
        });
    }

    internal ManuscriptVersion? CreateMilestone(string doc, string chapter, Milestone cause, DateTimeOffset when) => Write((connection, tx) =>
    {
        RequireDocument(connection, tx, doc);
        var current = ReadBlock(connection, tx, doc, chapter);
        if (current.Kind != BlockKind.Chapter || current.DeletedAt is not null) throw new InvalidOperationException("找不到有效章节。");
        if (cause == Milestone.BeforeExport) return RecordVersion(connection, tx, doc, null, current.Body.Plain, "导出前", true, when);
        if (cause != Milestone.Closeout) throw new ArgumentException("未知里程碑。");
        var key = $"closeout:{doc}:{DateKey(DateOnly.FromDateTime(when.DateTime))}";
        // 去重标记和版本同事务写入，同一天再次收工不重复创建版本。
        if (Scalar(connection, tx, "SELECT value FROM meta WHERE key=$key", ("$key", key)) is not null) return null;
        var version = RecordVersion(connection, tx, doc, null, current.Body.Plain, "当日首次收工", true, when);
        Execute(connection, tx, "INSERT INTO meta(key,value) VALUES($key,$id)", ("$key", key), ("$id", version.Id));
        return version;
    });

    internal ManuscriptVersion? MarkChapterDone(string doc, string chapter, long expectedChapterRevision) =>
        MarkChapterDoneWorkspace(doc, chapter, expectedChapterRevision).Version;

    internal ChapterCompletion MarkChapterDoneWorkspace(string doc, string chapter, long expectedChapterRevision) => Write((connection, tx) =>
    {
        RequireDocument(connection, tx, doc);
        var old = ReadBlock(connection, tx, doc, chapter);
        if (old.Kind != BlockKind.Chapter || old.DeletedAt is not null) throw new InvalidOperationException("找不到有效章节。");
        if (Revision(connection, tx, doc, chapter) != expectedChapterRevision)
            throw new StaleBlockException("章节已被其他窗口修改，请重新打开后再标记。");
        if (old.State == BlockStatus.Done) return new ChapterCompletion(ReadChapterWorkspace(connection, tx, doc, chapter), null);
        var now = DateTimeOffset.Now;
        var saved = old with { State = BlockStatus.Done, Timestamp = now.ToUnixTimeMilliseconds() };
        WriteCurrent(connection, tx, saved, insert: false);
        AppendVersion(connection, tx, saved, "update", CanonicalJson.Serialize(new
        {
            block_id = chapter, before_hash = old.Body.Hash, after_hash = saved.Body.Hash, delta = Delta(old, saved)
        }));
        var version = RecordVersion(connection, tx, doc, null, old.Body.Plain, "章节完成", true, now);
        return new ChapterCompletion(ReadChapterWorkspace(connection, tx, doc, chapter), version);
    });

    private static ManuscriptVersion RecordVersion(SqliteConnection connection, SqliteTransaction tx, string doc, string? label,
        string? chapterTitle, string? note, bool automatic, DateTimeOffset now)
    {
        var words = CountBookWords(connection, tx, doc);
        var previous = Scalar(connection, tx, "SELECT word_count FROM versions WHERE doc_id=$doc ORDER BY rowid DESC LIMIT 1", ("$doc", doc));
        var delta = words - Convert.ToInt64(previous ?? 0L);
        var sequence = Convert.ToInt64(Scalar(connection, tx, "SELECT COALESCE(MAX(seq),0) FROM ops WHERE doc_id=$doc", ("$doc", doc)));
        label ??= $"{chapterTitle} · {now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)} · {delta:+0;-0;0} 字";
        var version = new ManuscriptVersion(EntityIds.New(), doc, sequence, now.ToUnixTimeMilliseconds(), label, automatic, words, delta, note);
        Execute(connection, tx, """
            INSERT INTO versions(id,doc_id,seq,created_at,label,auto,word_count,delta_words,note)
            VALUES($id,$doc,$seq,$ts,$label,$auto,$words,$delta,$note)
            """, ("$id", version.Id), ("$doc", doc), ("$seq", sequence), ("$ts", version.CreatedAt), ("$label", label),
            ("$auto", automatic ? 1 : 0), ("$words", words), ("$delta", delta), ("$note", note));
        return version;
    }

    internal ImmutableArray<ManuscriptVersion> ReadVersions(string doc, int offset = 0, int limit = 80)
    {
        if (offset < 0 || limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        using var connection = Connect();
        RequireDocument(connection, null, doc);
        using var command = Command(connection, null, $"SELECT {VersionFields} FROM versions WHERE doc_id=$doc ORDER BY rowid DESC LIMIT $limit OFFSET $offset",
            ("$doc", doc), ("$limit", limit), ("$offset", offset));
        using var reader = command.ExecuteReader();
        var result = ImmutableArray.CreateBuilder<ManuscriptVersion>();
        while (reader.Read()) result.Add(ReadVersionEntry(reader));
        return result.ToImmutable();
    }

    internal HistoricalManuscript ReadVersionContent(string doc, string id)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        RequireDocument(connection, tx, doc);
        ManuscriptVersion version;
        using (var command = Command(connection, tx, $"SELECT {VersionFields} FROM versions WHERE doc_id=$doc AND id=$id",
                   ("$doc", doc), ("$id", id)))
        using (var reader = command.ExecuteReader())
            version = reader.Read() ? ReadVersionEntry(reader) : throw new KeyNotFoundException("找不到该作品的版本。");
        return new(version, ReadAt(connection, tx, doc, version.Sequence, includeDeleted: false));
    }

    internal RestoredChapter CopyVersionChapter(string doc, string chapter, string version, string title) => Write((connection, tx) =>
    {
        RequireDocument(connection, tx, doc);
        var current = ReadBlock(connection, tx, doc, chapter);
        if (current.Kind != BlockKind.Chapter || current.DeletedAt != null) throw new StaleBlockException("章节已移除。");
        var sequence = Scalar(connection, tx, "SELECT seq FROM versions WHERE doc_id=$doc AND id=$id",
            ("$doc", doc), ("$id", version)) ?? throw new KeyNotFoundException("找不到该作品的版本。");
        var blocks = ReadAt(connection, tx, doc, (long)sequence, includeDeleted: false);
        var original = blocks.SingleOrDefault(b => b.Id == chapter && b.Kind == BlockKind.Chapter)
            ?? throw new KeyNotFoundException("此版本没有当前章节。");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        title = ValidTitle(title);
        var copy = CreateOutlineBlock(connection, tx, doc, current.ParentId, BlockKind.Chapter, title, now);
        EditOutlineEntry(connection, tx, doc, copy.Id, copy.Sequence, title, original.Summary,
            original.BeatsJson == null ? [] : System.Text.Json.JsonSerializer.Deserialize<ImmutableArray<string>>(original.BeatsJson), null);
        string? previous = null;
        var ids = ImmutableDictionary.CreateBuilder<string, string>();
        foreach (var source in blocks.Where(b => b.ParentId == chapter && b.Kind.IsWritingBlock()).OrderBy(b => b.Order, StringComparer.Ordinal))
        {
            var spans = BlockBody.Parse(source.Body.Json).Spans.Select(span =>
            {
                if (span is not CommentSpan note) return span;
                var id = EntityIds.New();
                ids.Add(note.Id, id);
                return note with { Id = id };
            });
            var block = source with { Id = EntityIds.New(), ParentId = copy.Id, Body = new BlockBody(spans).Evaluate(),
                Sequence = 0, Timestamp = now, State = BlockStatus.Draft };
            WriteChapterBlock(connection, tx, null, block);
            AppendVersion(connection, tx, block, "insert", CanonicalJson.Serialize(new { block = StateFields(block), after_id = previous }));
            previous = block.Id;
        }
        return new RestoredChapter(copy.Id, ids.ToImmutable());
    });

    private static ManuscriptVersion ReadVersionEntry(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetString(4),
            reader.GetInt32(5) != 0, reader.GetInt64(6), reader.GetInt64(7), NullableString(reader, 8));

    internal ImmutableArray<TrashEntry> ReadTrash(string doc)
    {
        using var connection = Connect();
        RequireDocument(connection, null, doc);
        using var command = Command(connection, null, """
            SELECT b.id,b.parent_id,COALESCE(p.plain,'未归章'),b.plain,b.deleted_at,
              (SELECT MAX(v.seq) FROM block_versions v WHERE v.doc_id=b.doc_id AND v.block_id=b.id)
            FROM blocks b LEFT JOIN blocks p ON p.doc_id=b.doc_id AND p.id=b.parent_id
            WHERE b.doc_id=$doc AND b.deleted_at IS NOT NULL AND p.deleted_at IS NULL AND b.kind IN ('p','letter','poem','title','note','scene_break')
            ORDER BY b.deleted_at DESC,b.id
            """, ("$doc", doc));
        using var reader = command.ExecuteReader();
        var result = ImmutableArray.CreateBuilder<TrashEntry>();
        while (reader.Read()) result.Add(new(reader.GetString(0), NullableString(reader, 1), reader.GetString(2),
            reader.GetString(3), reader.GetInt64(4), reader.GetInt64(5)));
        return result.ToImmutable();
    }

    internal BlockSnapshot RestoreBlock(string doc, string id, long expectedSequence, DateTimeOffset when) => Write((connection, tx) =>
    {
        RequireDocument(connection, tx, doc);
        var old = ReadBlock(connection, tx, doc, id);
        if (!old.Kind.IsWritingBlock() || old.DeletedAt is null) throw new InvalidOperationException("该段落已不在回收站。");
        if (old.Sequence != expectedSequence) throw new StaleBlockException("回收站内容已变化，请刷新。");
        ValidateParent(connection, tx, doc, id, old.Kind, old.ParentId);
        var before = CountBookWords(connection, tx, doc);
        var now = when.ToUnixTimeMilliseconds();
        var updated = RestoreDeletedBlock(connection, tx, old, AvailableOrder(connection, tx, old), now);
        if (old.Kind.CountsAsBody()) UpdateDailyProgress(connection, tx, doc, DateOnly.FromDateTime(when.DateTime), before, now);
        return updated;
    });

    private static string AvailableOrder(SqliteConnection connection, SqliteTransaction tx, BlockSnapshot old)
    {
        var doc = old.DocumentId;
        var order = old.Order;
        var occupied = Scalar(connection, tx, """
            SELECT ord FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND deleted_at IS NULL AND ord=$ord
            """, ("$doc", doc), ("$parent", old.ParentId), ("$ord", order));
        if (occupied is not null)
        {
            // An appended chapter may have reused the deleted chapter's slot. Keep the new one after it.
            if (old.Kind == BlockKind.Chapter)
            {
                var previous = Scalar(connection, tx, """
                    SELECT ord FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND deleted_at IS NULL
                      AND ord<$ord COLLATE BINARY ORDER BY ord COLLATE BINARY DESC LIMIT 1
                    """, ("$doc", doc), ("$parent", old.ParentId), ("$ord", order)) as string;
                return FractionalIndex.Between(previous, order);
            }
            var next = Scalar(connection, tx, """
                SELECT ord FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND deleted_at IS NULL
                  AND ord>$ord COLLATE BINARY ORDER BY ord COLLATE BINARY LIMIT 1
                """, ("$doc", doc), ("$parent", old.ParentId), ("$ord", order)) as string;
            order = FractionalIndex.Between(order, next);
        }
        return order;
    }

    private static BlockSnapshot RestoreDeletedBlock(SqliteConnection connection, SqliteTransaction tx,
        BlockSnapshot old, string order, long now)
    {
        var restored = old with { DeletedAt = null, Order = order, Timestamp = now };
        WriteCurrent(connection, tx, restored, insert: false);
        return AppendVersion(connection, tx, restored, "update", CanonicalJson.Serialize(new
        {
            block_id = old.Id, before_hash = old.Body.Hash, after_hash = restored.Body.Hash, delta = Delta(old, restored)
        }));
    }
}

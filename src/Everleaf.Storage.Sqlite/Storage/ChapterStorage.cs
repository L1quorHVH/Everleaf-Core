using System.Collections.Immutable;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    private const string FirstChapterKey = "single_chapter_id";

    internal OpenChapter OpenFirstChapter()
    {
        using (var connection = Connect())
        using (var transaction = connection.BeginTransaction(deferred: true))
        {
            var id = FirstChapterId(connection, transaction);
            if (id is not null) return ReadChapter(connection, transaction, id);
        }
        return Write((connection, transaction) =>
        {
            var id = FirstChapterId(connection, transaction);
            if (id is not null) return ReadChapter(connection, transaction, id);
            var document = EntityIds.New();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Execute(connection, transaction, "INSERT INTO docs(id,title,created_at,updated_at) VALUES($id,'我的稿件',$ts,$ts)",
                ("$id", document), ("$ts", now));
            var chapter = NewBlock(document, null, EntityIds.New(), "a0", BlockKind.Chapter, "第一章", now);
            WriteChapterBlock(connection, transaction, null, chapter);
            AppendVersion(connection, transaction, chapter, "insert", CanonicalJson.Serialize(new { block = StateFields(chapter), after_id = (string?)null }));
            Execute(connection, transaction, "INSERT INTO meta(key,value) VALUES($key,$id)", ("$key", FirstChapterKey), ("$id", chapter.Id));
            return ReadChapter(connection, transaction, chapter.Id);
        });
    }

    private static string? FirstChapterId(SqliteConnection connection, SqliteTransaction transaction) =>
        Scalar(connection, transaction, "SELECT value FROM meta WHERE key=$key", ("$key", FirstChapterKey)) as string;

    private OpenChapter ReadChapter(SqliteConnection connection, SqliteTransaction transaction, string chapterId)
    {
        var doc = Scalar(connection, transaction, """
            SELECT b.doc_id FROM blocks b JOIN docs d ON d.id=b.doc_id
            WHERE b.id=$id AND b.kind='chapter' AND b.deleted_at IS NULL AND d.deleted_at IS NULL
            """, ("$id", chapterId)) as string ?? throw new InvalidDataException("找不到已记录的写作章节。");
        var chapter = ReadBlock(connection, transaction, doc, chapterId);
        var blocks = ReadParagraphs(connection, transaction, doc, chapterId);
        var canEdit = !IsReadOnly && SupportsAttributes(chapter.AttributesJson) &&
            blocks.All(block => block.Kind.IsWritingBlock() && SupportsAttributes(block.AttributesJson));
        var content = new ChapterContent(blocks.Select(ChapterParagraph.FromSnapshot).ToImmutableList());
        return new(doc, chapterId, chapter.Body.Plain, Revision(connection, transaction, doc, chapterId), content, !canEdit);
    }

    private static ImmutableArray<BlockSnapshot> ReadParagraphs(SqliteConnection connection, SqliteTransaction transaction, string doc, string chapter) =>
        ReadChapterBlocks(connection, transaction, doc, chapter, " AND b.deleted_at IS NULL");

    private static ImmutableArray<BlockSnapshot> ReadChapterBlocks(SqliteConnection connection, SqliteTransaction transaction,
        string doc, string chapter, string filter)
    {
        using var command = Command(connection, transaction, CurrentColumns +
            " WHERE b.doc_id=$doc AND b.parent_id=$chapter" + filter + " ORDER BY b.ord COLLATE BINARY",
            ("$doc", doc), ("$chapter", chapter));
        using var reader = command.ExecuteReader();
        var result = ImmutableArray.CreateBuilder<BlockSnapshot>();
        while (reader.Read()) result.Add(ReadCurrent(reader));
        return result.ToImmutable();
    }

    private static long Revision(SqliteConnection connection, SqliteTransaction transaction, string doc, string chapter) =>
        Convert.ToInt64(Scalar(connection, transaction, """
            SELECT COALESCE(MAX(v.seq),0) FROM block_versions v WHERE v.doc_id=$doc AND
              (v.block_id=$chapter OR v.block_id IN (SELECT b.block_id FROM block_versions b WHERE b.doc_id=$doc AND b.parent_id=$chapter))
            """, ("$doc", doc), ("$chapter", chapter)));

    internal long SaveChapter(OpenChapter chapter, long expectedRevision, ChapterCapture capture, DateOnly date) => Write((connection, transaction) =>
    {
        RequireDocument(connection, transaction, chapter.DocumentId);
        var current = ReadBlock(connection, transaction, chapter.DocumentId, chapter.ChapterId);
        if (current.Kind != BlockKind.Chapter || current.DeletedAt is not null ||
            Revision(connection, transaction, chapter.DocumentId, chapter.ChapterId) != expectedRevision)
            throw new StaleBlockException("稿件已在另一个窗口保存。请先导出本窗口的稿件。");
        var active = ReadParagraphs(connection, transaction, chapter.DocumentId, chapter.ChapterId).ToDictionary(b => b.Id);
        if (chapter.IsReadOnly || !SupportsAttributes(current.AttributesJson) ||
            active.Values.Any(block => !block.Kind.IsWritingBlock() || !SupportsAttributes(block.AttributesJson)))
            throw new InvalidOperationException("这个章节只能阅读。");
        // 如果撤销后与已落盘状态完全相同，这轮没有正文变化需要记录。
        if (active.Count == capture.Content.Paragraphs.Count && capture.Content.Paragraphs.All(paragraph =>
            active.TryGetValue(paragraph.Id, out var block) && Matches(block, paragraph, paragraph.ToBody().Evaluate())))
            return expectedRevision;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool textChanged = active.Count != capture.Content.Paragraphs.Count || capture.Content.Paragraphs.Any(p =>
            !active.TryGetValue(p.Id, out var original) || original.Body.Plain != p.Text);
        var before = textChanged ? CountBookWords(connection, transaction, chapter.DocumentId) : 0;
        foreach (var transition in capture.Transitions)
        {
            SyncParagraphs(connection, transaction, chapter, active, transition.Before, now);
            WriteStructure(connection, transaction, chapter, active, transition, now);
        }
        SyncParagraphs(connection, transaction, chapter, active, capture.Content, now);
        if (textChanged) UpdateDailyProgress(connection, transaction, chapter.DocumentId, date, before, now);
        return Revision(connection, transaction, chapter.DocumentId, chapter.ChapterId);
    });

    private static BlockSnapshot NewBlock(string doc, string? parent, string id, string order, BlockKind kind, string text, long now) =>
        new(id, doc, parent, order, kind, BlockBody.FromText(text).Evaluate(), null, null, null, BlockStatus.Draft, null, 0, now);

    private static bool SupportsAttributes(string? json)
    {
        try { _ = BlockAttributes.FromJson(json); return true; }
        catch (NotSupportedException) { return false; }
        catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException("已保存的块属性无效。", error);
        }
    }

    private static void WriteChapterBlock(SqliteConnection connection, SqliteTransaction transaction, BlockSnapshot? old, BlockSnapshot next)
    {
        if (old is null || old.Body.Hash != next.Body.Hash) EnsureBlob(connection, transaction, next.Body, next.Timestamp);
        WriteCurrent(connection, transaction, next, insert: old is null);
        if (old?.Body.Hash != next.Body.Hash)
        {
            if (old is not null) AddReference(connection, transaction, old.Body.Hash, -1);
            AddReference(connection, transaction, next.Body.Hash, 1);
        }
    }

    private static BlockSnapshot? FindRemoved(SqliteConnection connection, SqliteTransaction transaction, OpenChapter chapter, string id)
    {
        if (Scalar(connection, transaction, "SELECT id FROM blocks WHERE id=$id", ("$id", id)) is null) return null;
        var block = ReadBlock(connection, transaction, chapter.DocumentId, id);
        if (block.ParentId != chapter.ChapterId || block.DeletedAt is null || !block.Kind.IsWritingBlock())
            throw new InvalidOperationException("段落 ID 已属于其他内容。");
        return block;
    }

    private static bool Matches(BlockSnapshot block, ChapterParagraph paragraph, BodyEvaluation evaluated) =>
        block.Order == paragraph.Order && block.Kind == paragraph.Kind &&
        block.AttributesJson == paragraph.AttributesJson && block.Body.Hash == evaluated.Hash;

    private static BlockSnapshot ApplyParagraph(BlockSnapshot block, ChapterParagraph paragraph, BodyEvaluation evaluated, long now)
    {
        if (!paragraph.Kind.IsWritingBlock() || paragraph.Kind == BlockKind.SceneBreak && !paragraph.ToBody().Spans.IsEmpty)
            throw new InvalidOperationException("正文块类型或场景分隔内容无效。");
        return block with { Body = evaluated, Kind = paragraph.Kind, AttributesJson = paragraph.AttributesJson, DeletedAt = null, Timestamp = now };
    }

    private static void SyncParagraphs(SqliteConnection connection, SqliteTransaction transaction, OpenChapter chapter,
        Dictionary<string, BlockSnapshot> active, ChapterContent target, long now)
    {
        var ids = target.Paragraphs.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var old in active.Values.Where(b => !ids.Contains(b.Id)).ToArray())
        {
            var removed = old with { DeletedAt = now, Timestamp = now };
            WriteChapterBlock(connection, transaction, old, removed);
            AppendVersion(connection, transaction, removed, "delete", CanonicalJson.Serialize(new
            {
                block_id = old.Id, body_hash = old.Body.Hash, deleted_at = now
            }));
            active.Remove(old.Id);
        }
        string? previousKey = null;
        string? previousId = null;
        foreach (var paragraph in target.Paragraphs)
        {
            FractionalIndex.Validate(paragraph.Order);
            if (previousKey is not null && string.CompareOrdinal(previousKey, paragraph.Order) >= 0)
                throw new ArgumentException("段落顺序必须严格递增。");
            var evaluated = paragraph.ToBody().Evaluate();
            if (!active.TryGetValue(paragraph.Id, out var old) || !Matches(old, paragraph, evaluated))
            {
                old ??= FindRemoved(connection, transaction, chapter, paragraph.Id);
                var next = old is null
                    ? ApplyParagraph(NewBlock(chapter.DocumentId, chapter.ChapterId, paragraph.Id, paragraph.Order, paragraph.Kind, "", now), paragraph, evaluated, now)
                    : ApplyParagraph(old, paragraph, evaluated, now);
                if (next.Order != paragraph.Order) throw new ArgumentException("已有段落的顺序键不可改写。");
                WriteChapterBlock(connection, transaction, old, next);
                active[paragraph.Id] = old is null
                    ? AppendVersion(connection, transaction, next, "insert", CanonicalJson.Serialize(new { block = StateFields(next), after_id = previousId }))
                    : AppendVersion(connection, transaction, next, "update", CanonicalJson.Serialize(new
                    {
                        block_id = next.Id, before_hash = old.Body.Hash, after_hash = next.Body.Hash, delta = Delta(old, next)
                    }));
            }
            previousKey = paragraph.Order;
            previousId = paragraph.Id;
        }
    }

    private static void WriteStructure(SqliteConnection connection, SqliteTransaction transaction, OpenChapter chapter,
        Dictionary<string, BlockSnapshot> active, ChapterTransition change, long now)
    {
        var old = active[change.FirstId];
        var first = change.After.Paragraphs.Single(p => p.Id == old.Id);
        var surviving = ApplyParagraph(old, first, first.ToBody().Evaluate(), now);
        BlockSnapshot second;
        BlockSnapshot? previousSecond;
        string payload;
        if (change.Kind == ChapterStructure.Split)
        {
            var right = change.After.Paragraphs.Single(p => p.Id == change.SecondId);
            previousSecond = FindRemoved(connection, transaction, chapter, right.Id);
            second = ApplyParagraph(NewBlock(chapter.DocumentId, chapter.ChapterId, right.Id, right.Order, right.Kind, "", now),
                right, right.ToBody().Evaluate(), now);
            payload = CanonicalJson.Serialize(new
            {
                block_id = old.Id, new_block_id = second.Id, offset = change.Offset, before_hash = old.Body.Hash,
                left = StateFields(surviving), right = StateFields(second)
            });
            active[second.Id] = second;
        }
        else
        {
            previousSecond = active[change.SecondId];
            second = previousSecond with { DeletedAt = now, Timestamp = now };
            payload = CanonicalJson.Serialize(new
            {
                block_id = old.Id, merged_block_id = second.Id,
                before = new[] { MergeInput(old), MergeInput(previousSecond) },
                after = StateFields(surviving), merged_deleted_at = now
            });
            active.Remove(second.Id);
        }
        // 两个块共用同一个 op 序号。历史查询没有机会看到只裂开或合并一半的状态。
        WriteChapterBlock(connection, transaction, old, surviving);
        WriteChapterBlock(connection, transaction, previousSecond, second);
        var seq = AppendOperation(connection, transaction, surviving, change.Kind == ChapterStructure.Split ? "split" : "merge", payload);
        AppendVersionRow(connection, transaction, surviving, seq);
        AppendVersionRow(connection, transaction, second, seq);
        active[old.Id] = surviving;
    }

    private static Dictionary<string, object?> MergeInput(BlockSnapshot block)
    {
        var fields = StateFields(block);
        fields["block_id"] = block.Id;
        return fields;
    }
}

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    internal void SetBookDetails(string doc, BookDetails details) => Write((db, tx) =>
    {
        RequireDocument(db, tx, doc);
        var title = ValidTitle(details.Title);
        var series = details.SeriesId;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!string.IsNullOrWhiteSpace(details.NewSeries))
        {
            series = EntityIds.New();
            var last = Scalar(db, tx, "SELECT MAX(ord) FROM series") as string;
            Execute(db, tx, "INSERT INTO series(id,name,ord,created_at,updated_at) VALUES($id,$name,$ord,$ts,$ts)",
                ("$id", series), ("$name", ValidTitle(details.NewSeries)), ("$ord", FractionalIndex.Between(last, null)), ("$ts", now));
        }
        ValidateSeries(db, tx, series);
        var json = Scalar(db, tx, "SELECT meta_json FROM docs WHERE id=$id", ("$id", doc)) as string;
        var meta = json == null ? new JsonObject() : JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException("作品元数据格式不兼容，已保留原稿。");
        CanonicalJson.ValidateText(details.Author);
        CanonicalJson.ValidateText(details.Description);
        meta["author"] = details.Author.Trim();
        meta["description"] = details.Description.Trim();
        meta["everleaf_pin"] = details.Pinned ? "1" : "0";
        return Execute(db, tx, """
            UPDATE docs SET title=$title,meta_json=$meta,ord=CASE WHEN series_id IS $series THEN ord ELSE $ord END,
                series_id=$series,updated_at=$now WHERE id=$id
            """, ("$title", title), ("$meta", meta.ToJsonString()), ("$series", series),
            ("$ord", BookOrder(db, tx, series, doc)), ("$now", now), ("$id", doc));
    });

    internal CompositionResult Arrange(OpenChapter opened, long revision, ChapterChange change) => Write((db, tx) =>
    {
        var doc = opened.DocumentId;
        var id = opened.ChapterId;
        RequireDocument(db, tx, doc);
        if (Revision(db, tx, doc, id) != revision) throw new StaleBlockException("章节已有更新，请重新打开。");
        BlockSnapshot Chapter(string key)
        {
            var b = ReadBlock(db, tx, doc, key);
            if (b.Kind != BlockKind.Chapter || b.DeletedAt != null || !SupportsAttributes(b.AttributesJson))
                throw new ArgumentException("章节已移除或含有无法编辑的属性。");
            return b;
        }
        var source = Chapter(id);
        var when = DateTimeOffset.Now;
        var now = when.ToUnixTimeMilliseconds();
        var result = id;
        var ids = ImmutableDictionary.CreateBuilder<string,string>();
        string? Last(string? parent, string? before) => Scalar(db, tx, """
            SELECT MAX(ord COLLATE BINARY) FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND ($before IS NULL OR ord<$before)
            """, ("$doc", doc), ("$parent", parent), ("$before", before)) as string;
        string? Next(BlockSnapshot b) => Scalar(db, tx, """
            SELECT MIN(ord COLLATE BINARY) FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND ord>$ord
            """, ("$doc", doc), ("$parent", b.ParentId), ("$ord", b.Order)) as string;

        void Move(BlockSnapshot b, string? parent, string order)
        {
            var moved = b with { ParentId = parent, Order = order, Timestamp = now };
            WriteCurrent(db, tx, moved, false);
            AppendVersion(db, tx, moved, "move", CanonicalJson.Serialize(new
                { block_id = b.Id, from_parent = b.ParentId, to_parent = parent, from_ord = b.Order, to_ord = order }));
        }
        void Update(BlockSnapshot b, BlockSnapshot next)
        {
            next = next with { Timestamp = now };
            WriteChapterBlock(db, tx, b, next);
            AppendVersion(db, tx, next, "update", CanonicalJson.Serialize(new
                { block_id = b.Id, before_hash = b.Body.Hash, after_hash = next.Body.Hash, delta = Delta(b, next) }));
        }
        void Insert(BlockSnapshot b, string? previous)
        {
            WriteChapterBlock(db, tx, null, b);
            AppendVersion(db, tx, b, "insert", CanonicalJson.Serialize(new { block = StateFields(b), after_id = previous }));
        }
        string NewChapter(string title, bool copy)
        {
            var created = NewBlock(doc, source.ParentId, EntityIds.New(), FractionalIndex.Between(source.Order, Next(source)),
                BlockKind.Chapter, ValidTitle(title), now);
            if (copy) created = created with { Summary = source.Summary, BeatsJson = source.BeatsJson, AttributesJson = source.AttributesJson };
            Insert(created, id);
            return created.Id;
        }
        void AppendCopy(string from, string into)
        {
            var order = Last(into, null);
            var previous = ReadParagraphs(db, tx, doc, into).LastOrDefault()?.Id;
            foreach (var p in ReadParagraphs(db, tx, doc, from))
            {
                if (!p.Kind.IsWritingBlock() || !SupportsAttributes(p.AttributesJson)) throw new NotSupportedException("无法复制未知格式。");
                var body = new BlockBody(BlockBody.Parse(p.Body.Json).Spans.Select(span =>
                {
                    if (span is not CommentSpan c) return span;
                    ids.Add(c.Id, EntityIds.New());
                    return c with { Id = ids[c.Id] };
                }));
                order = FractionalIndex.Between(order, null);
                var copy = p with { Id = EntityIds.New(), ParentId = into, Order = order, Body = body.Evaluate(), Timestamp = now, Sequence = 0 };
                Insert(copy, previous);
                previous = copy.Id;
            }
        }
        switch (change)
        {
            case MoveChapters move:
            {
                if (move.Chapters.IsDefaultOrEmpty || move.Chapters.Distinct().Count() != move.Chapters.Length ||
                    move.Before != null && move.Chapters.Contains(move.Before)) throw new ArgumentException("请选择要移动的章节及有效目标。");
                var target = move.Before == null ? null : Chapter(move.Before);
                if (target != null && target.ParentId != move.Volume) throw new ArgumentException("目标章节不在所选卷。");
                var prev = Last(move.Volume, target?.Order);
                foreach (var key in move.Chapters)
                {
                    var b = Chapter(key);
                    ValidateParent(db, tx, doc, key, b.Kind, move.Volume);
                    prev = FractionalIndex.Between(prev, target?.Order);
                    Move(b, move.Volume, prev);
                }
                break;
            }
            case DuplicateChapter duplicate:
                result = NewChapter(duplicate.Title, true);
                AppendCopy(id, result);
                break;
            case SplitChapter split:
            {
                var live = ReadChapter(db, tx, id);
                var text = live.Content.Text;
                if (live.IsReadOnly || split.Caret <= 0 || split.Caret >= text.Length || char.IsLowSurrogate(text[split.Caret]))
                    throw new ArgumentException("请将光标放在正文中间。");
                RecordVersion(db, tx, doc, null, source.Body.Plain, "分章前", true, when);
                result = NewChapter(split.Title, false);
                int start = 0;
                foreach (var p in ReadParagraphs(db, tx, doc, id))
                {
                    int end = start + p.Body.Plain.Length;
                    if (start >= split.Caret) Move(p, result, p.Order);
                    else if (split.Caret < end)
                    {
                        var paragraph = ChapterParagraph.FromSnapshot(p);
                        var editor = new ChapterEditor(new([paragraph]));
                        editor.Replace(split.Caret - start, split.Caret - start, "", true);
                        var parts = editor.Content.Paragraphs;
                        Update(p, p with { Body = parts[0].ToBody().Evaluate() });
                        Insert(p with { Id = parts[1].Id, ParentId = result, Body = parts[1].ToBody().Evaluate(), Sequence = 0, Timestamp = now }, null);
                    }
                    start = end + 1;
                }
                if (HasCards(db, tx))
                {
                    var destination = ReadChapter(db, tx, result);
                    // A split exactly on LF consumes the boundary separator.
                    RemapChapter(db, tx, live, destination, destination.Content.Text.Length - text.Length, split.Caret);
                }
                break;
            }
            case MergeNextChapter merge:
            {
                var next = Chapter(merge.NextId);
                var following = Scalar(db, tx, """
                    SELECT id FROM blocks WHERE doc_id=$doc AND parent_id IS $volume AND kind='chapter'
                      AND deleted_at IS NULL AND ord>$ord ORDER BY ord COLLATE BINARY LIMIT 1
                    """, ("$doc", doc), ("$volume", source.ParentId), ("$ord", source.Order)) as string;
                if (following != next.Id) throw new ArgumentException("仅可合并同卷的下一章。");
                RecordVersion(db, tx, doc, null, source.Body.Plain, "合并前", true, when);
                static ImmutableArray<string> Beats(BlockSnapshot b) => b.BeatsJson == null ? [] : JsonSerializer.Deserialize<ImmutableArray<string>>(b.BeatsJson);
                var summary = string.Join("\n", new[] { source.Summary, next.Summary }.Where(s => !string.IsNullOrEmpty(s)));
                EditOutlineEntry(db, tx, doc, id, source.Sequence, source.Body.Plain, summary.Length == 0 ? null : summary,
                    Beats(source).AddRange(Beats(next)), revision);
                // Keep a complete, recoverable copy of the second chapter in the library trash.
                AppendCopy(next.Id, id);
                if (HasCards(db, tx))
                {
                    var original = ReadChapter(db, tx, next.Id);
                    var destination = ReadChapter(db, tx, id);
                    RemapChapter(db, tx, original, destination, destination.Content.Text.Length - original.Content.Text.Length);
                }
                DeleteOutline(db, tx, doc, next.Id, BlockKind.Chapter, next.Sequence);
                break;
            }
            case ChangeChapterStatus status when Enum.IsDefined(status.Status):
                if (source.State != status.Status)
                {
                    Update(source, source with { State = status.Status });
                    if (status.Status == BlockStatus.Done) RecordVersion(db, tx, doc, null, source.Body.Plain, "章节完成", true, when);
                }
                break;
            default: throw new ArgumentException("未知章节操作。");
        }
        return new CompositionResult(ReadChapterWorkspace(db, tx, doc, result), ids.ToImmutable());
    });
}

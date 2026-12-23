using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    internal ImmutableDictionary<string,long> ReadChapterCounts(string doc)
    {
        using var db = Connect();
        using var cmd = Command(db, null, $"""
            SELECT b.parent_id, SUM(b.word_count) FROM blocks b JOIN docs d ON d.id=b.doc_id
            WHERE b.doc_id=$doc AND d.deleted_at IS NULL AND b.deleted_at IS NULL
                AND b.parent_id IS NOT NULL AND b.kind IN {BodyKinds} GROUP BY b.parent_id
            """, ("$doc", doc));
        using var reader = cmd.ExecuteReader();
        var counts = ImmutableDictionary.CreateBuilder<string,long>();
        while (reader.Read()) counts.Add(reader.GetString(0),reader.GetInt64(1));
        return counts.ToImmutable();
    }

    internal ImmutableArray<DailyWriting> ReadWriting(string? doc, DateOnly start, DateOnly end)
    {
        if (start > end) throw new ArgumentException("开始日期不能晚于结束日期。");
        using var db = Connect();
        using var cmd = Command(db, null, """
            SELECT s.date, d.id, d.title, s.end_count-s.start_count
            FROM daily_stats s JOIN docs d ON s.doc_id=d.id
            WHERE d.deleted_at IS NULL AND ($doc IS NULL OR d.id=$doc) AND s.date BETWEEN $start AND $end
            ORDER BY s.date, d.id
            """, ("$doc", doc), ("$start", DateKey(start)), ("$end", DateKey(end)));
        var rows = ImmutableArray.CreateBuilder<DailyWriting>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add(new(DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
        return rows.ToImmutable();
    }

    // Optional extension of format 2. Opening an old library or reading statistics never upgrades it.
    private static bool HasCards(SqliteConnection db, SqliteTransaction? tx)
    {
        var version = Scalar(db, tx, "SELECT value FROM meta WHERE key='creative_version'") as string;
        var table = Scalar(db, tx, "SELECT name FROM sqlite_master WHERE type='table' AND name='creative_cards'");
        if (version == null && table == null) return false;
        if (version != "1" || table == null) throw new InvalidDataException("创作资料版本不受支持或缺少数据表。");
        return true;
    }

    private static void ValidateCard(CreativeCard card)
    {
        if (string.IsNullOrWhiteSpace(card.Name) || string.IsNullOrWhiteSpace(card.Id) ||
            string.IsNullOrWhiteSpace(card.DocumentId) || !Enum.IsDefined(card.Kind) ||
            card.Revision < 0 || card.Links.IsDefault || card.References.IsDefault ||
            card.Links.Contains(card.Id) || card.Links.Distinct().Count() != card.Links.Length ||
            card.Category == null || card.Description == null || card.Aliases == null || card.Detail == null ||
            card.References.Any(r => r == null || r.DocumentId != card.DocumentId || !Enum.IsDefined(r.Role) ||
                r.Offset < 0 || string.IsNullOrWhiteSpace(r.Quote) || string.IsNullOrEmpty(r.ParagraphId) ||
                string.IsNullOrEmpty(r.LastParagraphId) || string.IsNullOrEmpty(r.ChapterId) || r.Before == null || r.After == null))
            throw new InvalidDataException("创作资料或正文引用无效。");
    }

    private static ImmutableArray<CreativeCard> Cards(SqliteConnection db, SqliteTransaction? tx, string? doc)
    {
        if (!HasCards(db, tx)) return [];
        using var cmd = Command(db, tx, "SELECT doc_id,id,revision,payload FROM creative_cards WHERE $doc IS NULL OR doc_id=$doc ORDER BY rowid", ("$doc",doc));
        using var reader = cmd.ExecuteReader();
        var result = ImmutableArray.CreateBuilder<CreativeCard>();
        while (reader.Read())
        {
            var card = JsonSerializer.Deserialize<CreativeCard>(reader.GetString(3)) ?? throw new InvalidDataException("创作资料为空。");
            ValidateCard(card);
            if (card.DocumentId != reader.GetString(0) || card.Id != reader.GetString(1) || card.Revision != reader.GetInt64(2))
                throw new InvalidDataException("创作资料与索引不一致。");
            result.Add(card);
        }
        return result.ToImmutable();
    }

    internal ImmutableArray<CreativeCard> ReadCards(string doc)
    {
        using var db = Connect();
        using var tx = db.BeginTransaction(deferred: true);
        RequireDocument(db, tx, doc);
        return Cards(db, tx, doc);
    }

    // Rebind only references proven to land on a particular side of a split, or in the
    // exact paragraph copies produced by a merge. A plain duplicate never inherits links.
    private static void RemapChapter(SqliteConnection db, SqliteTransaction tx, OpenChapter original,
        OpenChapter destination, int shift, int cut = 0)
    {
        if (!HasCards(db, tx)) return;
        var doc = original.DocumentId;
        foreach (var card in Cards(db, tx, doc))
        {
            var changed = false;
            var references = card.References.Select(reference =>
            {
                if (reference.ChapterId != original.ChapterId) return reference;
                var pos = reference.Resolve(doc, original.ChapterId, original.Content);
                if (pos == null || pos.Start < cut) return reference;
                int a = pos.Start + shift, b = pos.End + shift;
                var target = destination.Content.Text;
                if (a < 0 || b > target.Length || !target.AsSpan(a, b-a).SequenceEqual(reference.Quote)) return reference;
                changed = true;
                return ManuscriptReference.Capture(doc, destination.ChapterId, destination.Content, a, b, reference.Role);
            }).ToImmutableArray();
            if (!changed) continue;
            var next = card with { References = references, Revision = checked(card.Revision + 1) };
            Execute(db, tx, "UPDATE creative_cards SET revision=$rev,payload=$payload WHERE doc_id=$doc AND id=$id",
                ("$rev", next.Revision), ("$payload", JsonSerializer.Serialize(next)), ("$doc", doc), ("$id", card.Id));
        }
    }

    internal CreativeCard SaveCard(CreativeCard card)
    {
        ValidateCard(card);
        using (var probe = Connect())
            if (!HasCards(probe, null))
                CreateBackup(Path.Combine(Path.GetDirectoryName(_path)!, "backups", $"before-creative-{EntityIds.New()}.zip"));

        return Write((db, tx) =>
        {
            var doc = card.DocumentId;
            RequireDocument(db, tx, doc);
            if (!HasCards(db, tx))
                Execute(db, tx, """
                    CREATE TABLE creative_cards (
                        doc_id TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE,
                        id TEXT NOT NULL, revision INTEGER NOT NULL CHECK(revision>0), payload TEXT NOT NULL,
                        PRIMARY KEY(doc_id,id));
                    INSERT INTO meta(key,value) VALUES('creative_version','1');
                    """);
            foreach (var link in card.Links)
                if (Scalar(db, tx, "SELECT 1 FROM creative_cards WHERE doc_id=$doc AND id=$id", ("$doc",doc), ("$id",link)) == null)
                    throw new ArgumentException("关联资料不属于当前作品。");
            var previous = Scalar(db, tx, "SELECT payload FROM creative_cards WHERE doc_id=$doc AND id=$id",
                ("$doc",doc), ("$id",card.Id)) as string;
            var old = previous == null ? null : JsonSerializer.Deserialize<CreativeCard>(previous);
            if ((old?.Revision ?? 0) != card.Revision || old != null && old.Kind != card.Kind)
                throw new StaleBlockException("资料已更改，请重新打开。");
            if (card.PlannedChapter != null && old?.PlannedChapter != card.PlannedChapter &&
                Scalar(db, tx, "SELECT 1 FROM blocks WHERE doc_id=$doc AND id=$id AND kind='chapter' AND deleted_at IS NULL",
                    ("$doc",doc), ("$id",card.PlannedChapter)) == null)
                throw new ArgumentException("计划章节不属于当前作品。");
            foreach (var r in card.References.Except(old?.References ?? []))
            {
                var chapter = ReadChapter(db, tx, r.ChapterId);
                if (chapter.DocumentId != doc || r.Resolve(doc, chapter.ChapterId, chapter.Content) == null)
                    throw new ArgumentException("原文已改变或无法唯一定位，请重新选择。");
            }
            var saved = card with { Revision = checked(card.Revision + 1) };
            Execute(db, tx, """
                INSERT INTO creative_cards(doc_id,id,revision,payload) VALUES($doc,$id,$rev,$json)
                ON CONFLICT(doc_id,id) DO UPDATE SET revision=excluded.revision,payload=excluded.payload
                """, ("$doc",doc), ("$id",saved.Id), ("$rev",saved.Revision), ("$json",JsonSerializer.Serialize(saved)));
            Execute(db, tx, "UPDATE docs SET updated_at=$now WHERE id=$doc", ("$doc",doc), ("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            return saved;
        });
    }
}

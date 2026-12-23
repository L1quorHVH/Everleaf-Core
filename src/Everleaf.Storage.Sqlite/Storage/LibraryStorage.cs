using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    private const string BodyKinds = "('p','letter','poem')";
    private static string ValidTitle(string value)
    {
        CanonicalJson.ValidateText(value);
        value = value.Trim();
        if (value.Length == 0 || value.ContainsAnyLineBreak()) throw new ArgumentException("名称须为一行非空文字。");
        return value;
    }

    internal LibraryShelf ReadShelf()
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        var series = ImmutableArray.CreateBuilder<SeriesEntry>();
        using (var command = Command(connection, tx, "SELECT id,name FROM series WHERE deleted_at IS NULL ORDER BY ord COLLATE BINARY"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) series.Add(new(reader.GetString(0), reader.GetString(1)));
        var books = ImmutableArray.CreateBuilder<ShelfBook>();
        using (var command = Command(connection, tx, $"""
            SELECT d.id,d.title,s.id,
             (SELECT COALESCE(SUM(b.word_count),0) FROM blocks b WHERE b.doc_id=d.id AND b.deleted_at IS NULL AND b.kind IN {BodyKinds}),
             (SELECT COUNT(*) FROM blocks b WHERE b.doc_id=d.id AND b.deleted_at IS NULL AND b.kind='chapter'),
             d.updated_at,
             (SELECT COUNT(*) FROM blocks b LEFT JOIN blocks p ON p.id=b.parent_id WHERE b.doc_id=d.id AND b.deleted_at IS NOT NULL AND p.deleted_at IS NULL
                AND b.kind IN ('p','letter','poem','title','note','scene_break')),
             CASE WHEN json_valid(d.meta_json) THEN d.meta_json ELSE json_object() END
            FROM docs d LEFT JOIN series s ON d.series_id=s.id AND s.deleted_at IS NULL
            WHERE d.deleted_at IS NULL ORDER BY d.updated_at DESC, d.ord COLLATE BINARY, d.id
            """))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                using var json = JsonDocument.Parse(reader.GetString(7));
                string Field(string key) => json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()! : "";
                books.Add(new(reader.GetString(0), reader.GetString(1), NullableString(reader, 2),
                    reader.GetInt64(3), reader.GetInt32(4), reader.GetInt64(5), reader.GetInt32(6))
                    { Author = Field("author"), Description = Field("description"), Pinned = Field("everleaf_pin") == "1" });
            }
        return new(series.ToImmutable(), books.ToImmutable(), IsReadOnly);
    }

    internal BookOutline ReadOutline(string doc)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        var title = Scalar(connection, tx, "SELECT title FROM docs WHERE id=$doc AND deleted_at IS NULL", ("$doc", doc)) as string
            ?? throw new KeyNotFoundException("找不到该作品。");
        using var command = Command(connection, tx, """
            SELECT b.id,b.parent_id,b.kind,b.plain,b.summary,b.beats_json,
              (SELECT MAX(seq) FROM block_versions v WHERE v.doc_id=b.doc_id AND v.block_id=b.id), b.state
            FROM blocks b WHERE b.doc_id=$doc AND b.deleted_at IS NULL AND b.kind IN ('chapter','volume')
            ORDER BY b.ord COLLATE BINARY,b.id
            """, ("$doc", doc));
        using var reader = command.ExecuteReader();
        var entries = ImmutableArray.CreateBuilder<OutlineEntry>();
        while (reader.Read())
        {
            var beats = reader.IsDBNull(5) ? [] : JsonSerializer.Deserialize<ImmutableArray<string>>(reader.GetString(5));
            entries.Add(new(reader.GetString(0), NullableString(reader, 1), BlockNames.ParseKind(reader.GetString(2)),
                reader.GetString(3), reader.GetInt64(6), NullableString(reader, 4), beats) { State = BlockNames.ParseStatus(reader.GetString(7)) });
        }
        return new(doc, title, entries.ToImmutable());
    }

    internal OpenChapter OpenChapter(string doc, string id)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        var chapter = ReadChapter(connection, tx, id);
        return chapter.DocumentId == doc ? chapter : throw new KeyNotFoundException("该章不属于当前作品。");
    }

    internal OpenChapter CreateBook(string title, string? seriesId) => CreateBookWorkspace(title, seriesId).Chapter;

    private static string InsertBook(SqliteConnection connection, SqliteTransaction tx, string title, string? seriesId, long now)
    {
        var id = EntityIds.New();
        ValidateSeries(connection, tx, seriesId);
        Execute(connection, tx, "INSERT INTO docs(id,title,series_id,ord,created_at,updated_at) VALUES($id,$title,$series,$ord,$ts,$ts)",
            ("$id", id), ("$title", ValidTitle(title)), ("$series", seriesId), ("$ord", BookOrder(connection, tx, seriesId, id)), ("$ts", now));
        return id;
    }

    internal string ImportBook(string title, ImmutableArray<ImportedChapter> chapters)
    {
        if (chapters.IsDefaultOrEmpty) throw new ArgumentException("作品至少需要一章。");
        return Write((connection, tx) =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var id = InsertBook(connection, tx, title, null, now);
            // Preserve block history and word counts without crediting existing text to today's writing goal.
            string? volume = null, volumeTitle = null;
            foreach (var chapter in chapters)
            {
                if (chapter == null || chapter.Paragraphs.IsDefault) throw new ArgumentException("章节内容无效。");
                if (chapter.Volume == null) volume = volumeTitle = null;
                else if (chapter.StartsVolume || volumeTitle != chapter.Volume)
                {
                    volumeTitle = chapter.Volume;
                    volume = CreateOutlineBlock(connection, tx, id, null, BlockKind.Volume, ValidTitle(volumeTitle), now).Id;
                }
                var parent = CreateOutlineBlock(connection, tx, id, volume, BlockKind.Chapter, ValidTitle(chapter.Title), now);
                string? previous = null, order = null;
                foreach (var line in chapter.Paragraphs)
                {
                    CanonicalJson.ValidateText(line);
                    order = FractionalIndex.Between(order, null);
                    var block = NewBlock(id, parent.Id, EntityIds.New(), order, BlockKind.Paragraph, line, now);
                    WriteChapterBlock(connection, tx, null, block);
                    AppendVersion(connection, tx, block, "insert", CanonicalJson.Serialize(new { block = StateFields(block), after_id = previous }));
                    previous = block.Id;
                }
            }
            return id;
        });
    }

    internal ChapterWorkspace CreateBookWorkspace(string title, string? seriesId)
    {
        return Write((connection, tx) =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var id = InsertBook(connection, tx, title, seriesId, now);
            var first = CreateOutlineBlock(connection, tx, id, null, BlockKind.Chapter, "第一章", now);
            return ReadChapterWorkspace(connection, tx, id, first.Id);
        });
    }

    internal ChapterWorkspace OpenChapterWorkspace(string doc, string id)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        return ReadChapterWorkspace(connection, tx, doc, id);
    }

    internal ChapterWorkspace CreateChapterWorkspace(string doc, string? volume, string title)
    {
        title = ValidTitle(title);
        return Write((connection, tx) =>
        {
            RequireDocument(connection, tx, doc);
            ValidateParent(connection, tx, doc, "", BlockKind.Chapter, volume);
            var chapter = CreateOutlineBlock(connection, tx, doc, volume, BlockKind.Chapter, title,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            return ReadChapterWorkspace(connection, tx, doc, chapter.Id);
        });
    }

    private ChapterWorkspace ReadChapterWorkspace(SqliteConnection connection, SqliteTransaction tx, string doc, string id)
    {
        var block = ReadBlock(connection, tx, doc, id);
        if (block.Kind != BlockKind.Chapter || block.DeletedAt is not null)
            throw new KeyNotFoundException("找不到该章节。");
        var chapter = ReadChapter(connection, tx, id);
        var beats = block.BeatsJson is null ? [] : JsonSerializer.Deserialize<ImmutableArray<string>>(block.BeatsJson);
        return new(chapter, new(id, block.ParentId, block.Kind, block.Body.Plain,
            block.Sequence, block.Summary, beats) { State = block.State });
    }

    internal ChapterWorkspace SaveChapterOutline(string doc, string id, long sequence, long revision,
        string title, string? summary, ImmutableArray<string> beats) => Write((connection, tx) =>
    {
        if (ReadBlock(connection, tx, doc, id).Kind != BlockKind.Chapter)
            throw new ArgumentException("编辑会话只接受章节章纲。");
        EditOutlineEntry(connection, tx, doc, id, sequence, title, summary, beats, revision);
        return ReadChapterWorkspace(connection, tx, doc, id);
    });

    internal SeriesEntry CreateSeries(string name)
    {
        name = ValidTitle(name);
        return Write((connection, tx) =>
        {
            var id = EntityIds.New();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var last = Scalar(connection, tx, "SELECT ord FROM series WHERE deleted_at IS NULL ORDER BY ord COLLATE BINARY DESC LIMIT 1") as string;
            Execute(connection, tx, "INSERT INTO series(id,name,ord,created_at,updated_at) VALUES($id,$name,$ord,$ts,$ts)",
                ("$id", id), ("$name", name), ("$ord", FractionalIndex.Between(last, null)), ("$ts", now));
            return new SeriesEntry(id, name);
        });
    }

    internal void EditBook(string doc, string title, string? seriesId)
    {
        title = ValidTitle(title);
        Write((connection, tx) =>
        {
            RequireDocument(connection, tx, doc);
            ValidateSeries(connection, tx, seriesId);
            return Execute(connection, tx, """
                UPDATE docs SET title=$title,ord=CASE WHEN series_id IS $series THEN ord ELSE $ord END,series_id=$series,updated_at=$ts WHERE id=$doc
                """, ("$title", title), ("$series", seriesId), ("$ord", BookOrder(connection, tx, seriesId, doc)), ("$doc", doc),
                ("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        });
    }

    private static string BookOrder(SqliteConnection connection, SqliteTransaction tx, string? seriesId, string doc)
    {
        var last = Scalar(connection, tx, """
            SELECT ord FROM docs WHERE series_id IS $series AND deleted_at IS NULL AND id<>$doc ORDER BY ord COLLATE BINARY DESC LIMIT 1
            """, ("$series", seriesId), ("$doc", doc)) as string;
        return FractionalIndex.Between(last, null);
    }

    private static void ValidateSeries(SqliteConnection connection, SqliteTransaction tx, string? seriesId)
    {
        if (seriesId is not null && Scalar(connection, tx, "SELECT id FROM series WHERE id=$id AND deleted_at IS NULL", ("$id", seriesId)) is null)
            throw new KeyNotFoundException("找不到该系列。");
    }

    internal BlockSnapshot CreateOutlineEntry(string doc, string? volume, BlockKind kind, string title)
    {
        title = ValidTitle(title);
        if (!kind.IsContainer()) throw new ArgumentException("目录只允许卷和章。");
        return Write((connection, tx) =>
        {
            RequireDocument(connection, tx, doc);
            ValidateParent(connection, tx, doc, "", kind, volume);
            return CreateOutlineBlock(connection, tx, doc, volume, kind, title, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        });
    }

    private static BlockSnapshot CreateOutlineBlock(SqliteConnection connection, SqliteTransaction tx, string doc,
        string? parent, BlockKind kind, string title, long now)
    {
        var previousId = Scalar(connection, tx, """
            SELECT id FROM blocks WHERE doc_id=$doc AND parent_id IS $parent AND deleted_at IS NULL ORDER BY ord COLLATE BINARY DESC LIMIT 1
            """, ("$doc", doc), ("$parent", parent)) as string;
        // Reserve the positions of deleted siblings so that a later restore does not displace new entries.
        var previousOrder = Scalar(connection, tx, """
            SELECT MAX(ord COLLATE BINARY) FROM blocks WHERE doc_id=$doc AND parent_id IS $parent
            """, ("$doc", doc), ("$parent", parent)) as string;
        var block = NewBlock(doc, parent, EntityIds.New(), FractionalIndex.Between(previousOrder, null), kind, title, now);
        WriteChapterBlock(connection, tx, null, block);
        return AppendVersion(connection, tx, block, "insert", CanonicalJson.Serialize(new { block = StateFields(block), after_id = previousId }));
    }

    internal BlockSnapshot EditOutlineEntry(string doc, string id, long sequence, string title, string? summary,
        ImmutableArray<string> beats, long? expectedChapterRevision) => Write((connection, tx) =>
            EditOutlineEntry(connection, tx, doc, id, sequence, title, summary, beats, expectedChapterRevision));

    private BlockSnapshot EditOutlineEntry(SqliteConnection connection, SqliteTransaction tx,
        string doc, string id, long sequence, string title, string? summary,
        ImmutableArray<string> beats, long? expectedChapterRevision)
    {
        title = ValidTitle(title);
        if (summary is not null) CanonicalJson.ValidateText(summary);
        if (beats.IsDefault) throw new ArgumentException("情节点数组未初始化。");
        foreach (var beat in beats) CanonicalJson.ValidateText(beat);
        var old = RequireEditable(connection, tx, doc, id, sequence);
        if (!old.Kind.IsContainer()) throw new ArgumentException("只有卷章能修改章纲。");
        if (expectedChapterRevision is { } revision && Revision(connection, tx, doc, id) != revision)
            throw new StaleBlockException("本章已有其他窗口保存的正文，请重新打开此章。");
        // 章纲修改也产生完整块历史，保留已有的排版属性和状态。
        var next = old with { Body = BlockBody.FromText(title).Evaluate(), Summary = summary,
            BeatsJson = beats.IsEmpty && old.BeatsJson is null ? null : CanonicalJson.Serialize(beats), Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        var delta = Delta(old, next);
        if (delta.Count == 0) return old;
        WriteChapterBlock(connection, tx, old, next);
        return AppendVersion(connection, tx, next, "update", CanonicalJson.Serialize(new
        {
            block_id = id, before_hash = old.Body.Hash, after_hash = next.Body.Hash, delta
        }));
    }

    internal BookProgress ReadProgress(string doc, DateOnly date)
    {
        using var connection = Connect();
        using var command = Command(connection, null, $"""
            SELECT COALESCE(SUM(word_count),0),COALESCE(SUM(char_count),0),
              COALESCE((SELECT end_count-start_count FROM daily_stats WHERE doc_id=$doc AND date=$date),0)
            FROM blocks WHERE doc_id=$doc AND deleted_at IS NULL AND kind IN {BodyKinds}
            """, ("$doc", doc), ("$date", DateKey(date)));
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static string DateKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static long CountBookWords(SqliteConnection connection, SqliteTransaction tx, string doc) =>
        Convert.ToInt64(Scalar(connection, tx, $"""
            SELECT COALESCE(SUM(word_count),0) FROM blocks WHERE doc_id=$doc AND deleted_at IS NULL AND kind IN {BodyKinds}
            """, ("$doc", doc)));

    private static void UpdateDailyProgress(SqliteConnection connection, SqliteTransaction tx, string doc, DateOnly date, long before, long now) =>
        Execute(connection, tx, """
            INSERT INTO daily_stats(doc_id,date,start_count,end_count,updated_at) VALUES($doc,$date,$before,$after,$ts)
            ON CONFLICT(doc_id,date) DO UPDATE SET
              -- 移除两次编辑之间由导入、复制、拆并、恢复等产生的字数差额。
              start_count=daily_stats.start_count + (excluded.start_count-daily_stats.end_count),
              end_count=excluded.end_count,updated_at=excluded.updated_at
            """, ("$doc", doc), ("$date", DateKey(date)), ("$before", before), ("$after", CountBookWords(connection, tx, doc)), ("$ts", now));
}

using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    internal BookExport ReadExport(string doc, string? chapter)
    {
        BookExport Capture(SqliteConnection connection, SqliteTransaction tx)
        {
            var title = ReadExportTitle(connection, tx, doc);
            if (!IsReadOnly)
            {
                var chapterTitle = chapter is null ? title : ReadBlock(connection, tx, doc, chapter).Body.Plain;
                RecordVersion(connection, tx, doc, null, chapterTitle, "导出前", true, DateTimeOffset.Now);
            }
            return new(title, ReadCurrent(connection, tx, doc, includeDeleted: false));
        }

        // 写入里程碑与读取整书用同一事务，导出的就是该版点的正文。
        if (!IsReadOnly) return Write(Capture);
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        return Capture(connection, tx);
    }

    private static string ReadExportTitle(SqliteConnection connection, SqliteTransaction tx, string doc) =>
        Scalar(connection, tx, "SELECT title FROM docs WHERE id=$doc AND deleted_at IS NULL", ("$doc", doc)) as string
        ?? throw new KeyNotFoundException("找不到该作品。");

    internal void WriteOpenArchive(Stream output)
    {
        using var connection = Connect();
        using var tx = connection.BeginTransaction(deferred: true);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var books = new List<(string Id, string Title)>();
        using (var command = Command(connection, tx, "SELECT id,title FROM docs WHERE deleted_at IS NULL ORDER BY ord COLLATE BINARY,id"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) books.Add((reader.GetString(0), reader.GetString(1)));

        using (var index = CreateTextEntry(zip, "作品目录.txt"))
        {
            index.WriteLine("每部作品的 TXT 含全部当前段落、摘要、情节点、注音和批注。");
            index.WriteLine("data 内的 UTF-8 JSON Lines 保留结构、回收站、历史正文和版本。每行是一条记录。");
            foreach (var (id, title) in books) index.WriteLine($"{id}\t{title}");
        }

        foreach (var (id, title) in books)
        {
            using var text = CreateTextEntry(zip, $"作品/{id}.txt");
            var book = new BookExport(title, ReadCurrent(connection, tx, id, includeDeleted: false));
            text.WriteLine(book.Title);
            foreach (var block in book.InOrder())
            {
                if (block.Kind.IsContainer()) text.WriteLine($"\n{block.Body.Plain}");
                else if (block.Kind == BlockKind.SceneBreak) text.WriteLine("＊　＊　＊");
                else if (block.Kind == BlockKind.Note) text.WriteLine($"［作者备注］{block.Body.Plain}");
                else if (block.Kind.IsWritingBlock()) text.WriteLine(block.Body.Plain);
                if (block.Summary is { } summary) text.WriteLine($"［摘要］{summary}");
                if (block.BeatsJson is { } beats)
                    foreach (var beat in JsonSerializer.Deserialize<ImmutableArray<string>>(beats)) text.WriteLine($"［情节点］{beat}");
                foreach (var span in BlockBody.Parse(block.Body.Json).Spans)
                {
                    if (span is RubySpan ruby) text.WriteLine($"［注音］{ruby.Base}：{ruby.Rt}");
                    if (span is CommentSpan comment) text.WriteLine($"［批注］{comment.Text}");
                }
            }
        }

        foreach (var table in new[] { "series", "docs", "blocks", "block_versions", "versions", "ops", "daily_stats" })
            WriteRows(zip, connection, tx, table, $"SELECT * FROM {table}");
        if (HasCards(connection, tx)) WriteRows(zip, connection, tx, "creative_cards", "SELECT * FROM creative_cards");
        WriteRows(zip, connection, tx, "bodies", "SELECT hash,zdata,raw_len FROM blobs", decodeBody: true);
        WriteAttachmentEntries(zip, Path.Combine(Path.GetDirectoryName(_path)!, "attachments"));
    }

    private static readonly JsonSerializerOptions OpenJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static void WriteRows(ZipArchive zip, SqliteConnection connection, SqliteTransaction tx, string name, string sql, bool decodeBody = false)
    {
        using var output = CreateTextEntry(zip, $"data/{name}.jsonl");
        using var command = Command(connection, tx, sql);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (decodeBody)
            {
                var hash = reader.GetString(0);
                var body = BlobCodec.ReadBody((byte[])reader.GetValue(1), reader.GetInt32(2), hash);
                using var json = JsonDocument.Parse(body);
                output.WriteLine(JsonSerializer.Serialize(new { hash, body = json.RootElement }, OpenJson));
            }
            else
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++) row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
                output.WriteLine(JsonSerializer.Serialize(row, OpenJson));
            }
        }
    }

    private static StreamWriter CreateTextEntry(ZipArchive zip, string name) =>
        new(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));

    private static void WriteAttachmentEntries(ZipArchive zip, string path)
    {
        if (!Directory.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("附件目录不能是链接。");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
            zip.CreateEntryFromFile(file, "attachments/" + Path.GetRelativePath(path, file).Replace('\\', '/'), CompressionLevel.Optimal);
    }
}

using System.Collections.Immutable;
using System.Text;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    internal SearchResults Search(string document, string query, string? chapter = null, int limit = 100)
    {
        CanonicalJson.ValidateText(query);
        query = query.Trim();
        if (query.Length == 0 || query.Contains('\0')) return SearchResults.Empty;
        if (query.Length > 512) throw new ArgumentException("检索词最多 512 个字符。");
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        using var connection = Connect();
        using var transaction = connection.BeginTransaction(deferred: true);
        RequireDocument(connection, transaction, document);
        if (chapter is not null && ReadBlock(connection, transaction, document, chapter) is not { Kind: BlockKind.Chapter, DeletedAt: null })
            throw new KeyNotFoundException("找不到本章。");
        var useFts = query.EnumerateRunes().Take(3).Count() == 3;
        var body = FindMatches(connection, transaction, document, chapter, query, useFts, SearchField.Body, limit + 1);
        var summary = FindMatches(connection, transaction, document, chapter, query, useFts, SearchField.Summary, limit + 1);
        return new([.. body.Take(limit)], [.. summary.Take(limit)], body.Length > limit || summary.Length > limit);
    }

    private static ImmutableArray<SearchHit> FindMatches(SqliteConnection connection, SqliteTransaction transaction,
        string document, string? chapter, string query, bool useFts, SearchField field, int limit)
    {
        // 列名与类型条件只来自固定分支。用户输入始终为参数，FTS 按字面短语解析。
        var column = field == SearchField.Body ? "plain" : "summary";
        var kinds = field == SearchField.Body ? BodyKinds : "('chapter','volume')";
        var source = useFts ? "blocks_fts JOIN blocks b ON b.rowid=blocks_fts.rowid" : "blocks b";
        var match = useFts ? "blocks_fts MATCH $term" : $"b.{column} LIKE $term ESCAPE '\\'";
        var scope = field == SearchField.Body ? "b.parent_id=$chapter" : "b.id=$chapter";
        var term = useFts ? column + " : \"" + query.Replace("\"", "\"\"") + "\"" :
            "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        using var command = Command(connection, transaction, $"""
            SELECT b.id,b.{column},
              CASE WHEN b.kind='chapter' THEN b.id WHEN parent.kind='chapter' THEN parent.id END,
              CASE WHEN b.kind IN ('chapter','volume') THEN b.plain
                   WHEN parent.kind='chapter' THEN parent.plain ELSE '未归章' END
            FROM {source}
              LEFT JOIN blocks parent ON parent.doc_id=b.doc_id AND parent.id=b.parent_id
              LEFT JOIN blocks grand ON grand.doc_id=b.doc_id AND grand.id=parent.parent_id
            WHERE b.doc_id=$doc AND b.deleted_at IS NULL AND parent.deleted_at IS NULL AND grand.deleted_at IS NULL
              AND b.kind IN {kinds} AND ($chapter IS NULL OR {scope}) AND {match}
            ORDER BY COALESCE(grand.ord,parent.ord,b.ord) COLLATE BINARY,
                     COALESCE(parent.ord,b.ord) COLLATE BINARY,b.ord COLLATE BINARY,b.id
            """, ("$doc", document), ("$chapter", chapter), ("$term", term));
        using var reader = command.ExecuteReader();
        var matches = ImmutableArray.CreateBuilder<SearchHit>();
        while (matches.Count < limit && reader.Read())
        {
            var text = reader.GetString(1);
            var offset = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (offset < 0) continue;
            var from = Math.Max(0, offset - 22);
            var to = Math.Min(text.Length, offset + query.Length + 44);
            if (from > 0 && char.IsLowSurrogate(text[from])) from--;
            if (to < text.Length && char.IsLowSurrogate(text[to])) to++;
            var snippet = (from > 0 ? "…" : "") + text[from..to].ReplaceLineEndings(" ") + (to < text.Length ? "…" : "");
            matches.Add(new(reader.GetString(0), NullableString(reader, 2), reader.GetString(3), field, offset,
                query.Length, snippet, text));
        }
        return matches.ToImmutable();
    }
}

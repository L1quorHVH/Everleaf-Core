using System.Collections.Immutable;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Microsoft.Data.Sqlite;

namespace Everleaf.Core.Storage;

internal sealed partial class ManuscriptStore
{
    internal ImmutableArray<LibraryTrashItem> ReadLibraryTrash()
    {
        using var connection = Connect();
        using var command = Command(connection, null, """
            SELECT id,title,NULL,NULL,deleted_at,NULL FROM docs WHERE deleted_at IS NOT NULL
            UNION ALL
            SELECT d.id,d.title,b.id,b.plain,b.deleted_at,b.kind FROM blocks b JOIN docs d ON d.id=b.doc_id
            LEFT JOIN blocks p ON p.id=b.parent_id
            WHERE d.deleted_at IS NULL AND b.kind IN ('chapter','volume') AND b.deleted_at IS NOT NULL AND p.deleted_at IS NULL
            ORDER BY 5 DESC,1,3
            """);
        using var reader = command.ExecuteReader();
        var items = ImmutableArray.CreateBuilder<LibraryTrashItem>();
        while (reader.Read()) items.Add(new(reader.GetString(0), reader.GetString(1), NullableString(reader, 2),
            NullableString(reader, 3), reader.GetInt64(4), reader.IsDBNull(5) ? BlockKind.Document : BlockNames.ParseKind(reader.GetString(5))));
        return items.ToImmutable();
    }

    internal void DeleteBook(string doc) => Write((connection, tx) =>
    {
        RequireDocument(connection, tx, doc);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Execute(connection, tx, "DELETE FROM meta WHERE key=$key AND value IN (SELECT id FROM blocks WHERE doc_id=$doc)",
            ("$key", FirstChapterKey), ("$doc", doc));
        return Execute(connection, tx, "UPDATE docs SET deleted_at=$ts,updated_at=$ts WHERE id=$doc", ("$ts", now), ("$doc", doc));
    });

    internal ImmutableArray<string> DeleteOutline(string doc, string id, BlockKind kind, long sequence) =>
        Write((connection, tx) => DeleteOutline(connection, tx, doc, id, kind, sequence));

    private ImmutableArray<string> DeleteOutline(SqliteConnection connection, SqliteTransaction tx, string doc, string id, BlockKind kind, long sequence, long? originalCount = null)
    {
        var root = RequireEditable(connection, tx, doc, id, sequence);
        if (!kind.IsContainer() || kind != root.Kind) throw new ArgumentException("请选择有效的卷或章节。");
        var when = DateTimeOffset.Now;
        var before = originalCount ?? CountBookWords(connection, tx, doc);
        // The batch timestamp identifies exactly the live subtree removed by this transaction.
        var last = Convert.ToInt64(Scalar(connection, tx,
            "SELECT COALESCE(MAX(deleted_at),0) FROM blocks WHERE doc_id=$doc", ("$doc", doc)));
        var now = Math.Max(when.ToUnixTimeMilliseconds(), checked(last + 1));
        var removed = ImmutableArray.CreateBuilder<string>();
        void Remove(BlockSnapshot block)
        {
            if (!SupportsAttributes(block.AttributesJson)) throw new NotSupportedException("包含未知属性，无法安全删除。");
            if (block.Kind.IsContainer())
            {
                foreach (var child in ReadParagraphs(connection, tx, doc, block.Id))
                {
                    if (!(child.Kind.IsWritingBlock() || block.Kind == BlockKind.Volume && child.Kind == BlockKind.Chapter))
                        throw new NotSupportedException("卷章中含有无法识别的内容。");
                    Remove(child);
                }
            }
            if (block.Kind == BlockKind.Chapter) removed.Add(block.Id);
            var deleted = block with { DeletedAt = now, Timestamp = now };
            WriteCurrent(connection, tx, deleted, insert: false);
            AppendVersion(connection, tx, deleted, "delete", CanonicalJson.Serialize(new
            {
                block_id = block.Id, body_hash = block.Body.Hash, deleted_at = now
            }));
        }
        Remove(root);
        Execute(connection, tx, """
            DELETE FROM meta WHERE key=$key AND value IN
            (SELECT id FROM blocks WHERE doc_id=$doc AND kind='chapter' AND deleted_at=$ts)
            """, ("$key", FirstChapterKey), ("$doc", doc), ("$ts", now));
        if (Scalar(connection, tx, "SELECT id FROM blocks WHERE doc_id=$doc AND kind='chapter' AND deleted_at IS NULL LIMIT 1",
                ("$doc", doc)) is null)
            CreateOutlineBlock(connection, tx, doc, root.ParentId, BlockKind.Chapter, "未命名章节", now);
        UpdateDailyProgress(connection, tx, doc, DateOnly.FromDateTime(when.DateTime), before, now);
        return removed.ToImmutable();
    }

    internal void RestoreLibraryItem(LibraryTrashItem item) => Write((connection, tx) =>
    {
        var doc = item.DocumentId;
        var when = DateTimeOffset.Now;
        var now = when.ToUnixTimeMilliseconds();
        if (item.Kind == BlockKind.Document && item.EntryId == null)
        {
            if (Execute(connection, tx, "UPDATE docs SET deleted_at=NULL,updated_at=$ts WHERE id=$doc AND deleted_at=$deleted",
                    ("$ts", now), ("$doc", doc), ("$deleted", item.DeletedAt)) != 1)
                throw new StaleBlockException("作品已不在回收站，请刷新。");
            return true;
        }

        RequireDocument(connection, tx, doc);
        if (item.EntryId is not { } id || !item.Kind.IsContainer()) throw new ArgumentException("无效的回收站条目。");
        var root = ReadBlock(connection, tx, doc, id);
        if (root.Kind != item.Kind || root.DeletedAt != item.DeletedAt)
            throw new StaleBlockException("项目已不在回收站，请刷新。");
        ValidateParent(connection, tx, doc, id, root.Kind, root.ParentId);
        var before = CountBookWords(connection, tx, doc);
        void Restore(BlockSnapshot block)
        {
            RestoreDeletedBlock(connection, tx, block, block.Kind.IsContainer() ? AvailableOrder(connection, tx, block) : block.Order, now);
            if (!block.Kind.IsContainer()) return;
            foreach (var child in ReadChapterBlocks(connection, tx, doc, block.Id, " AND b.deleted_at IS NOT NULL"))
                if (child.DeletedAt == root.DeletedAt) Restore(child);
        }
        Restore(root);
        UpdateDailyProgress(connection, tx, doc, DateOnly.FromDateTime(when.DateTime), before, now);
        return true;
    });
}

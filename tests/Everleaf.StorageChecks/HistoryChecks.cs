using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;

internal static class HistoryChecks
{
    internal static void Run(string directory)
    {
        var path = Path.Combine(directory, "history.db");
        var service = new ManuscriptService(path);
        var a = service.CreateBook("甲", null);
        var b = service.CreateBook("乙", null);
        var editor = new ChapterEditor(a.Content);
        editor.Replace(0, 0, "风雨 night12");
        var id = editor.Content.Paragraphs[0].Id;
        var revision = a.Revision;
        void Save()
        {
            var capture = editor.Capture();
            revision = service.SaveChapter(a, revision, capture);
            editor.Acknowledge(capture);
        }
        var count = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            count++;
        }
        Save();
        var first = service.CreateNamedVersion(a.DocumentId, "初稿", "备注");
        editor.ToggleStyle(0, 1, TextStyle.Bold);
        Save();
        var second = service.CreateNamedVersion(a.DocumentId, "加粗", null);
        var bookHistory = service.ReadVersions(a.DocumentId);
        Check(!first.IsAutomatic && bookHistory.Any(v => v.Id == first.Id) && second.DeltaWords == 0 &&
              bookHistory.Any(v => v.Id == second.Id) && first.Sequence < second.Sequence, "同字数命名版本不可折叠");
        var before = service.ReadVersionContent(a.DocumentId, first.Id);
        var formatted = service.ReadVersionContent(a.DocumentId, second.Id);
        Check(ChangedBlock.Between(before.Blocks, formatted.Blocks).Single().Change == BlockChange.Formatting, "同文不同格式须单独标识");
        try { service.ReadVersionContent(b.DocumentId, first.Id); throw new InvalidOperationException("串书"); }
        catch (KeyNotFoundException) { count++; }
        var word = TextDifference.Compare("风雨 night12🌙", "风雪 night42🌙");
        Check(string.Concat(word.Before.Where(run => run.Changed).Select(run => run.Text)) == "雨night12" &&
              string.Concat(word.After.Where(run => run.Changed).Select(run => run.Text)) == "雪night42", "中文逐字、英文数字按词，差异使用原文");
        Check(string.Concat(word.Before.Select(run => run.Text)) == "风雨 night12🌙", "差异拼接应恢复原文及换行空格");
        var done = service.MarkChapterDone(a.DocumentId, a.ChapterId, revision)!;
        revision = done.Sequence;
        Check(done.IsAutomatic && service.ReadVersionContent(a.DocumentId, done.Id).Blocks.Single(block => block.Id == a.ChapterId).State == BlockStatus.Done, "章节完成和里程碑同一事务");
        Check(service.MarkChapterDone(a.DocumentId, a.ChapterId, revision) is null, "重复标完成不能重复生成版本");
        Check(service.CreateMilestone(a.DocumentId, a.ChapterId, Milestone.Closeout) is { IsAutomatic: true } &&
              service.CreateMilestone(a.DocumentId, a.ChapterId, Milestone.Closeout) is null, "当日收工去重");
        Check(service.CreateMilestone(a.DocumentId, a.ChapterId, Milestone.BeforeExport) is { IsAutomatic: true }, "导出前生成自动版本");

        editor.RemoveBlockAt(0, 0);
        Check(editor.Undo() is not null && editor.Content.Paragraphs[0].Id == id, "入回收站前可撤销删除");
        editor.Redo();
        Save();
        var removed = service.ReadTrash(a.DocumentId).Single();
        Check(removed.Id == id && service.ReadTrash(b.DocumentId).IsEmpty, "回收站按作品隔离");
        var shelf = service.ReadShelf();
        Check(shelf.Books.Single(book => book.Id == a.DocumentId) is { TrashCount: 1, UpdatedAt: > 0 } &&
              shelf.Books.Single(book => book.Id == b.DocumentId).TrashCount == 0, "书架显示实际更新时间与回收站数量");
        Check(service.ReadVersionContent(a.DocumentId, first.Id).Blocks.Any(block => block.Id == id) &&
              service.ReadAt(a.DocumentId, removed.Sequence).All(block => block.Id != id), "删除后旧版仍有稿件，删除版点不含稿件");
        var occupant = service.AddBlock(a.DocumentId, a.ChapterId, "a0", new(BlockKind.Paragraph, BlockBody.FromText("新段")));
        var right = service.AddBlock(a.DocumentId, a.ChapterId, "a1", new(BlockKind.Paragraph, BlockBody.FromText("后段")));
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "CREATE TRIGGER fail_restore BEFORE INSERT ON block_versions BEGIN SELECT RAISE(ABORT,'test'); END";
        sql.ExecuteNonQuery();
        try { service.RestoreBlock(a.DocumentId, id, removed.Sequence); throw new InvalidOperationException("应当失败"); }
        catch (SqliteException) { count++; }
        Check(service.ReadTrash(a.DocumentId).Single() == removed, "取回失败时回收站和删除历史保持原样");
        sql.CommandText = "DROP TRIGGER fail_restore";
        sql.ExecuteNonQuery();
        var restored = service.RestoreBlock(a.DocumentId, id, removed.Sequence);
        Check(restored.Id == id && restored.DeletedAt is null && string.CompareOrdinal(restored.Order, occupant.Order) > 0 &&
              string.CompareOrdinal(restored.Order, right.Order) < 0, "排序冲突时保留两段和恢复 ID");
        Check(service.ReadTrash(a.DocumentId).IsEmpty && service.Search(a.DocumentId, "风雨").Body.Single().BlockId == id,
            "取回后可检索且不再出现在回收站");
        Check(service.ReadShelf().Books.Single(book => book.Id == a.DocumentId).TrashCount == 0, "取回后书架计数同步");
        Check(service.ReadAt(a.DocumentId, removed.Sequence).All(block => block.Id != id), "取回不改写过往版点");
        sql.CommandText = """
            SELECT COUNT(*) FROM blobs z WHERE ref_count !=
              (SELECT COUNT(*) FROM blocks b WHERE b.body_hash=z.hash) +
              (SELECT COUNT(*) FROM block_versions v WHERE v.body_hash=z.hash)
            """;
        Check(Convert.ToInt64(sql.ExecuteScalar()) == 0, "恢复写入仍保持引用计数一致");
        Console.WriteLine($"PASS: {count} history and trash checks");
    }
}

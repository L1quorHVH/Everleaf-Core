using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;

internal static class LibraryChecks
{
    internal static async Task RunAsync(string directory)
    {
        var path = Path.Combine(directory, "library.db");
        var service = new ManuscriptService(path);
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            count++;
        }
        var existing = service.OpenFirstChapter();
        var series = service.CreateSeries("旅行系列");
        var a = service.CreateBook("山野", series.Id);
        var b = service.CreateBook("海岸", null);
        Check(service.ReadShelf().Books.Any(book => book.Id == existing.DocumentId), "P2 稿件须自动出现在书架");
        service.EditBook(b.DocumentId, "海岸线", series.Id);
        Check(service.ReadShelf().Books.Single(book => book.Id == b.DocumentId) is { Title: "海岸线" } book && book.SeriesId == series.Id, "作品重命名与移入系列");
        var volume = service.CreateOutlineEntry(a.DocumentId, null, BlockKind.Volume, "远行");
        var second = service.CreateOutlineEntry(a.DocumentId, volume.Id, BlockKind.Chapter, "第二章");
        var changed = service.EditOutlineEntry(a.DocumentId, second.Id, second.Sequence, "第二章 归来", "雪夜归家", ["敲门", "见面"]);
        var outline = service.ReadOutline(a.DocumentId);
        Check(outline.Entries.Single(entry => entry.Id == second.Id) is { Title: "第二章 归来", Summary: "雪夜归家" } entry &&
              entry.VolumeId == volume.Id && entry.Beats.SequenceEqual(["敲门", "见面"]), "卷章层级和章纲应读回");
        Check(service.ReadAt(a.DocumentId, second.Sequence).Single(block => block.Id == second.Id).Summary is null &&
              service.ReadAt(a.DocumentId, changed.Sequence).Single(block => block.Id == second.Id).Summary == "雪夜归家", "章纲修改产生历史");
        try { service.OpenChapter(b.DocumentId, second.Id); throw new InvalidOperationException("跨书打开不应成功"); }
        catch (KeyNotFoundException) { count++; }
        var editorA = new ChapterEditor(a.Content);
        editorA.Replace(0, 0, "群山");
        var day1 = new DateOnly(2026, 12, 1);
        var day2 = day1.AddDays(1);
        var revA = service.SaveChapter(a, a.Revision, editorA.Capture(), day1);
        var a2 = service.OpenChapter(a.DocumentId, second.Id);
        var editorA2 = new ChapterEditor(a2.Content);
        editorA2.Replace(0, 0, "月亮");
        service.SaveChapter(a2, a2.Revision, editorA2.Capture(), day1);
        try
        {
            service.EditOutlineEntry(a.DocumentId, second.Id, changed.Sequence, "失效的改名", null, [], a2.Revision);
            throw new InvalidOperationException("改章纲不能确认一个比当前稿件更旧的会话");
        }
        catch (StaleBlockException) { count++; }
        editorA.Replace(0, 2, "");
        service.SaveChapter(a, revA, editorA.Capture(), day2);
        var reopened = new ManuscriptService(path);
        Check(reopened.ReadProgress(a.DocumentId, day1).TodayNet == 4, "同一本书的两个章节共同累计当天净增");
        Check(reopened.ReadProgress(a.DocumentId, day2) == new BookProgress(2, 2, -2), "标题和摘要排除，删除后今日净增允许负数");
        Check(reopened.OpenChapter(a.DocumentId, a2.ChapterId).Content.Text == "月亮" && reopened.OpenChapter(b.DocumentId, b.ChapterId).Content.Text == "", "重开后各书各章独立");

        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var trigger = connection.CreateCommand();
            trigger.CommandText = "CREATE TRIGGER fail_book BEFORE INSERT ON blocks BEGIN SELECT RAISE(ABORT,'fail chapter'); END";
            trigger.ExecuteNonQuery();
            try { service.CreateBook("失效作品", null); throw new InvalidOperationException("故障未触发"); }
            catch (SqliteException) { count++; }
            Check(!service.ReadShelf().Books.Any(item => item.Title == "失效作品"), "默认章节插入失败须回滚作品");
            trigger.CommandText = "DROP TRIGGER fail_book";
            trigger.ExecuteNonQuery();
        }
        var clock = new TestClock(new DateTimeOffset(2026, 12, 1, 23, 59, 59, TimeSpan.Zero));
        var session = new ChapterEditor(b.Content);
        var autosave = new ChapterAutosave(session, b.Revision, (revision, capture, date) => service.SaveChapter(b, revision, capture, date), clock);
        session.Replace(0, 0, "甲乙");
        session.Replace(1, 1, "", split: true);
        autosave.MarkEdited();
        clock.Now = clock.Now.AddSeconds(2);
        session.Replace(3, 3, "丙丁");
        autosave.MarkEdited();
        Check(await autosave.FlushAsync(), $"跨午夜两批均应成功保存。{autosave.Error}");
        Check(service.ReadProgress(b.DocumentId, day1).TodayNet == 2 && service.ReadProgress(b.DocumentId, day2).TodayNet == 2, "跨午夜批次按输入日期分别记账");
        Check(service.ReadOperations(b.DocumentId).Count(op => op.Kind == "split") == 1, "跨天快照不能重放已提交结构变化");
        Console.WriteLine($"PASS: {count} library checks");
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

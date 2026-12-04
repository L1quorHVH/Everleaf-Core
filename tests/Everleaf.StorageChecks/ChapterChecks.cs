using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;
using System.Diagnostics;

internal static class ChapterChecks
{
    internal static void SaveAndWait(string path)
    {
        var service = new ManuscriptService(path);
        var chapter = service.OpenFirstChapter();
        var editor = new ChapterEditor(chapter.Content);
        editor.Replace(0, 0, "已提交\n第二行");
        service.SaveChapter(chapter, chapter.Revision, editor.Capture());
        editor.Replace(editor.Content.Text.Length, editor.Content.Text.Length, "未提交");
        Console.WriteLine("ready");
        Console.Out.Flush();
        Console.ReadLine();
    }

    internal static async Task VerifyCrashRecoveryAsync(string directory)
    {
        var path = Path.Combine(directory, "crash.db");
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("未找到测试程序入口。");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ChapterChecks).Assembly.Location);
        start.ArgumentList.Add("--chapter-crash-worker");
        start.ArgumentList.Add(path);
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("无法启动独立检查进程。");
        try
        {
            if (await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) != "ready")
                throw new InvalidOperationException("检查进程未完成写库。");
            worker.Kill();
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (!worker.HasExited) worker.Kill();
        }
        var reopened = new ManuscriptService(path).OpenFirstChapter();
        if (reopened.Content.Text != "已提交\n第二行") throw new InvalidOperationException("强制结束进程后应读回最后一次成功提交的稿件。");
        Console.WriteLine("PASS: chapter recovery after forced process termination");
    }

    internal static async Task RunAsync(string directory)
    {
        var count = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            count++;
        }
        var path = Path.Combine(directory, "chapter.db");
        var service = new ManuscriptService(path);
        var opened = service.OpenFirstChapter();
        Check(opened.Content.Paragraphs.IsEmpty, "首次打开是空章");
        var editor = new ChapterEditor(opened.Content);
        var revision = opened.Revision;
        void Save()
        {
            var capture = editor.Capture();
            revision = service.SaveChapter(opened, revision, capture);
            editor.Acknowledge(capture);
        }
        editor.Replace(0, 0, "甲乙\nEnglish😀");
        var firstId = editor.Content.Paragraphs.Single().Id;
        editor.Replace(1, 1, "", split: true);
        var rightId = editor.Content.Paragraphs[1].Id;
        Check(editor.Content.Text == "甲\n乙\nEnglish😀", "软硬换行显示与模型应一致");
        Check(editor.Content.Paragraphs[0].Id == firstId, "段中分裂保留前段的 ID");
        Save();
        var split = service.ReadOperations(opened.DocumentId).Single(op => op.Kind == "split");
        var atSplit = service.ReadAt(opened.DocumentId, split.Sequence).Where(b => b.ParentId == opened.ChapterId).ToArray();
        Check(atSplit.Length == 2 && atSplit.All(block => block.Sequence == split.Sequence), "分裂后两段应共用一个版本点");
        Check(atSplit[1].Body.Plain == "乙\nEnglish😀" && atSplit[1].AttributesJson == "{\"v\":1}", "分裂继承规则与软换行落盘");
        var reopened = new ManuscriptService(path).OpenFirstChapter();
        Check(reopened.ChapterId == opened.ChapterId && reopened.Content.Paragraphs.SequenceEqual(editor.Content.Paragraphs), "重开需要读回相同章节和段落");

        editor.Replace(1, 2, "");
        Check(editor.Content.Paragraphs.Single().Id == firstId, "合并保留前段 ID");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER fail_merge BEFORE INSERT ON block_versions WHEN NEW.deleted_at IS NOT NULL
            BEGIN SELECT RAISE(ABORT,'injected merge failure'); END
            """;
        command.ExecuteNonQuery();
        var autosave = new ChapterAutosave(editor, revision, (sequence, capture) => service.SaveChapter(opened, sequence, capture));
        autosave.MarkEdited();
        Check(!await autosave.FlushAsync() && autosave.IsDirty && autosave.Status == SaveStatus.Failed && autosave.Error is SqliteException,
            "真实写库失败应保留自动保存的待提交状态");
        Check(service.OpenFirstChapter().Content.Paragraphs.SequenceEqual(reopened.Content.Paragraphs), "第二个历史行失败须回滚整笔合并");
        Check(editor.Content.Paragraphs.Single().Text == "甲乙\nEnglish😀", "写库失败后内存稿保持可用");
        command.CommandText = "DROP TRIGGER fail_merge";
        command.ExecuteNonQuery();
        Check(await autosave.FlushAsync() && !autosave.IsDirty && autosave.Status == SaveStatus.Saved, "故障解除后可重试保存同一内存稿");
        revision = autosave.Revision;
        var merge = service.ReadOperations(opened.DocumentId).Single(op => op.Kind == "merge");
        Check(service.ReadAt(opened.DocumentId, merge.Sequence, includeDeleted: true).Single(b => b.Id == rightId).DeletedAt is not null, "合并应软删除后段");
        editor.Undo();
        Save();
        Check(service.OpenFirstChapter().Content.Paragraphs[1].Id == rightId, "保存后的撤销须用相同 ID 恢复段落");
        editor.Redo();
        Save();
        Check(service.OpenFirstChapter().Content.Paragraphs.Single().Id == firstId, "保存后的重做应还原合并结果");

        editor.Replace(0, 0, "", split: true);
        Check(editor.Content.Paragraphs[1].Id == firstId, "段首插入空段不改变原块 ID");
        editor.Replace(0, 1, "");
        Check(editor.Content.Paragraphs.Single().Id == firstId, "删除前面的空段要保留后段");
        var end = editor.Content.Text.Length;
        editor.Replace(end, end, "", split: true);
        Check(editor.Content.Paragraphs[0].Id == firstId && editor.Content.Paragraphs[1].Text.Length == 0, "段尾插入空段");
        editor.Replace(0, editor.Content.Text.Length, "整章替换");
        Check(editor.Content.Paragraphs.Single().Text == "整章替换", "章内跨段选区替换");

        Save();
        try { service.SaveChapter(opened, reopened.Revision, editor.Capture()); throw new InvalidOperationException("旧稿错误覆盖"); }
        catch (StaleBlockException) { count++; }
        command.CommandText = """
            SELECT COUNT(*) FROM blobs z WHERE ref_count !=
              (SELECT COUNT(*) FROM blocks b WHERE b.body_hash=z.hash) +
              (SELECT COUNT(*) FROM block_versions v WHERE v.body_hash=z.hash)
            """;
        Check(Convert.ToInt64(command.ExecuteScalar()) == 0, "结构变化、回滚和撤销后的引用计数");
        for (var i = 0; i < 510; i++) editor.Replace(0, 0, "字");
        for (var i = 0; i < 500; i++)
            if (editor.Undo() is null) throw new InvalidOperationException("撤销容量少于 500 步");
        Check(editor.Undo() is null, "撤销只保留最后 500 步");
        Console.WriteLine($"PASS: {count} chapter storage checks");
    }

    internal static async Task VerifyTrialAsync(string directory)
    {
        var path = Path.Combine(directory, "trial.db");
        var service = new ManuscriptService(path);
        var book = service.CreateBook("长篇试写", null);
        var chapterIds = new List<string> { book.ChapterId };
        const string seed = "雨停以后，窗外的树叶仍在轻轻摇晃。她翻开笔记，写下故事的第一行。";
        var filler = string.Concat(Enumerable.Repeat(seed, 40));
        const string needle = "霜梧影";
        const int linesPerChapter = 20;
        const int lineLength = 1000;
        var populated = 0;
        foreach (var total in new[] { 1, 10, 50 })
        {
            while (populated < total)
            {
                if (populated == chapterIds.Count)
                    chapterIds.Add(service.CreateOutlineEntry(book.DocumentId, null, BlockKind.Chapter, $"第 {populated + 1} 章").Id);
                var chapter = service.OpenChapter(book.DocumentId, chapterIds[populated]);
                var paragraphs = new List<ChapterParagraph>();
                string? order = null;
                for (var line = 0; line < linesPerChapter; line++)
                {
                    var marker = populated == 0 && line == 0 ? needle : $"{populated + 1:D2}章{line + 1:D2}段";
                    order = FractionalIndex.Between(order, null);
                    paragraphs.Add(new(EntityIds.New(), order, marker + filler[..(lineLength - marker.Length)]));
                }
                service.SaveChapter(chapter, chapter.Revision, new(new([.. paragraphs]), []));
                populated++;
            }

            var watch = Stopwatch.StartNew();
            var reopened = new ManuscriptService(path);
            var outline = reopened.ReadOutline(book.DocumentId);
            var chapterAtEnd = reopened.OpenChapter(book.DocumentId, chapterIds[^1]);
            var openMs = watch.Elapsed.TotalMilliseconds;
            if (outline.Entries.Count(entry => entry.Kind == BlockKind.Chapter) != total ||
                chapterAtEnd.Content.Paragraphs.Sum(paragraph => paragraph.Text.Length) != linesPerChapter * lineLength)
                throw new InvalidOperationException("重开后的卷章目录或正文规模不符。");

            double Search(string query)
            {
                watch.Restart();
                var hit = reopened.Search(book.DocumentId, query).Body.Single();
                var elapsed = watch.Elapsed.TotalMilliseconds;
                if (hit.ChapterId != chapterIds[0]) throw new InvalidOperationException("长篇检索定位到错误章节。");
                return elapsed;
            }
            var shortMs = Search(needle[..1]);
            var longMs = Search(needle);
            Console.WriteLine($"Trial {total * linesPerChapter * lineLength:N0} UTF-16 units: reopen {openMs:F1} ms, 1-char search {shortMs:F1} ms, 3-char search {longMs:F1} ms");
        }

        for (var visit = 1; visit <= 6; visit++)
        {
            var chapterId = visit % 2 == 0 ? chapterIds[^1] : chapterIds[0];
            var chapter = service.OpenChapter(book.DocumentId, chapterId);
            var editor = new ChapterEditor(chapter.Content);
            var autosave = new ChapterAutosave(editor, chapter.Revision, (revision, capture) => service.SaveChapter(chapter, revision, capture));
            var end = editor.Content.Text.Length;
            editor.Replace(end, end, $"｜第{visit}次续写");
            autosave.MarkEdited();
            if (!await autosave.FlushAsync()) throw new InvalidOperationException("切换章节前的保存失败。", autosave.Error);
        }
        var resumed = new ManuscriptService(path);
        if (!resumed.OpenChapter(book.DocumentId, chapterIds[0]).Content.Text.EndsWith("｜第1次续写｜第3次续写｜第5次续写", StringComparison.Ordinal) ||
            !resumed.OpenChapter(book.DocumentId, chapterIds[^1]).Content.Text.EndsWith("｜第2次续写｜第4次续写｜第6次续写", StringComparison.Ordinal))
            throw new InvalidOperationException("来回切换并重开后，续写丢失或串章。");
        Console.WriteLine("PASS: trial writing, chapter switching and reopen");
    }
}

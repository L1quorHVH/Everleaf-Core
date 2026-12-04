using Everleaf.Core.Domain;
using Everleaf.Core.Services;

internal static class SearchChecks
{
    internal static void Run(string directory)
    {
        var service = new ManuscriptService(Path.Combine(directory, "search.db"));
        var a = service.CreateBook("A", null);
        var b = service.CreateBook("B", null);
        var second = service.CreateOutlineEntry(a.DocumentId, null, BlockKind.Chapter, "第二章");
        service.EditOutlineEntry(a.DocumentId, second.Id, second.Sequence, "第二章", "茶凉透了，暗藏伏笔。", []);
        var text = new BlockBody([new TextSpan("先说“茶凉"), new RubySpan("透", "tou hidden"), new TextSpan("了”。\nA%_\\中"),
            new CommentSpan("id", "秘密批注")]);
        var hit = service.AddBlock(a.DocumentId, a.ChapterId, "a0", new(BlockKind.Paragraph, text));
        service.AddBlock(a.DocumentId, second.Id, "a0", new(BlockKind.Letter, BlockBody.FromText("茶凉透了")));
        service.AddBlock(a.DocumentId, a.ChapterId, "a1", new(BlockKind.Note, BlockBody.FromText("茶凉透了")));
        service.AddBlock(b.DocumentId, b.ChapterId, "a0", new(BlockKind.Paragraph, BlockBody.FromText("茶凉透了")));
        var count = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            count++;
        }
        foreach (var query in new[] { "茶", "凉透", "茶凉透了" })
        {
            var found = service.Search(a.DocumentId, query);
            Check(found.Body.Length == 2 && found.Summary.Single().BlockId == second.Id, "长短词应分别命中正文和摘要");
            Check(found.Body[0].BlockId == hit.Id && found.Body[0].SourceText.Substring(found.Body[0].Offset, found.Body[0].Length) == query,
                "正文命中按作品位置排列，偏移对齐纯文本");
        }
        var chapter = service.Search(a.DocumentId, "茶", a.ChapterId);
        Check(chapter.Body.Single().BlockId == hit.Id && chapter.Summary.IsEmpty, "本章查找不能串章或串摘要");
        Check(service.Search(a.DocumentId, "tou").Body.IsEmpty && service.Search(a.DocumentId, "秘密批注").Body.IsEmpty, "注音和批注不得混入检索");
        Check(service.Search(a.DocumentId, "%").Body.Single().BlockId == hit.Id &&
              service.Search(a.DocumentId, "_\\").Body.Single().BlockId == hit.Id, "短查询特殊字符必须按字面处理");
        Check(service.Search(a.DocumentId, "\" OR *").Body.IsEmpty, "FTS 特殊字符必须按字面处理");
        Check(service.Search(a.DocumentId, "茶", limit: 1).HasMore, "有超过请求数量的结果时提供截断标记");
        service.DeleteBlock(a.DocumentId, hit.Id, hit.Sequence);
        Check(service.Search(a.DocumentId, "茶凉透了").Body.Length == 1 && service.Search(a.DocumentId, "茶").Body.Length == 1,
            "长短路径均排除软删除");
        var resumed = new ManuscriptService(Path.Combine(directory, "search.db"));
        Check(resumed.Search(b.DocumentId, "茶凉透了").Body.Single().ChapterId == b.ChapterId, "重开后按作品隔离");
        Console.WriteLine($"PASS: {count} search checks");
    }
}

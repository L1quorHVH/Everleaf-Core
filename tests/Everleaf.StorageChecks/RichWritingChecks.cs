using Everleaf.Core.Domain;
using Everleaf.Core.Services;

internal static class RichWritingChecks
{
    internal static void Run(string directory)
    {
        var count = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            count++;
        }
        void Reject(Action edit, string message)
        {
            try { edit(); }
            catch (InvalidOperationException) { count++; return; }
            throw new InvalidOperationException(message);
        }
        var path = Path.Combine(directory, "rich.db");
        var service = new ManuscriptService(path);
        var opened = service.OpenFirstChapter();
        var editor = new ChapterEditor(opened.Content);
        var revision = opened.Revision;
        void Save()
        {
            var capture = editor.Capture();
            revision = service.SaveChapter(opened, revision, capture);
            editor.Acknowledge(capture);
        }
        editor.Replace(0, 0, "甲乙丙丁");
        var id = editor.Content.Paragraphs[0].Id;
        editor.ToggleStyle(0, 2, TextStyle.Bold);
        Reject(() => editor.ToggleStyle(1, 3, TextStyle.Italic), "区间不允许叠加");
        editor.ToggleStyle(2, 4, TextStyle.Italic);
        editor.Replace(0, 2, "戊己");
        Check(editor.Content.Paragraphs[0].ToBody().Spans[0] is TextSpan { Value: "戊己", Style: TextStyle.Bold }, "替换整个加粗词仍应继承格式");
        editor.Replace(1, 3, "辛");
        Check(editor.Content.Paragraphs[0].ToBody().Spans[0] is TextSpan { Value: "戊辛", Style: TextStyle.Bold }, "跨格式替换应继承起点格式");
        editor.Undo();
        Check(editor.Content.Text == "戊己丙丁", "一次撤销同时还原文字和格式");
        editor.AddComment(1, 1, "锚点向前吸附");
        Check(editor.Content.Paragraphs[0].Marks.Any(r => r is { Start: 0, Mark: CommentMark }), "加批注会吸附到格式边界");
        editor.Replace(1, 1, "", split: true);
        Save();
        var split = service.ReadOperations(opened.DocumentId).Single(op => op.Kind == "split");
        var history = service.ReadAt(opened.DocumentId, split.Sequence).Where(b => b.ParentId == opened.ChapterId).ToArray();
        Check(history[0].Id == id && history.All(b => b.Sequence == split.Sequence), "富文本分段应保留左 ID，两段处于同一历史点");
        Check(BlockBody.Parse(history[1].Body.Json).Spans[0] is TextSpan { Value: "己", Style: TextStyle.Bold }, "分段后偏移正确");
        editor.Replace(1, 2, "");
        editor.SetBlockKind(0, 0, BlockKind.Letter);
        editor.SetBlockAttributes(0, 0, new(Align: "center", IndentChars: 0, PageBreakBefore: true));
        Save();
        var reopened = new ManuscriptService(path).OpenFirstChapter();
        var letter = reopened.Content.Paragraphs.Single();
        Check(letter.Id == id && letter.Kind == BlockKind.Letter && letter.Text == "戊己丙丁", "块类型切换不改 ID 或投影");
        Check(BlockAttributes.FromJson(letter.AttributesJson) is { Align: "center", IndentChars: 0, PageBreakBefore: true }, "排版属性保存后应读回");
        Check(!reopened.IsReadOnly && letter.Marks.Any(r => r.Mark is CommentMark) && letter.Marks.Any(r => r.Mark is StyleMark), "重开时保留富文本编辑能力和批注");
        Reject(() => editor.SetBlockKind(0, 0, BlockKind.SceneBreak), "非空正文不得静默清空");
        editor.SetBlockKind(0, 0, BlockKind.Note);
        editor.Replace(4, 4, "", split: true);
        editor.SetBlockKind(5, 5, BlockKind.SceneBreak);
        Check(editor.Content.ExportText == "＊　＊　＊", "TXT 过滤作者备注并导出场景记号");
        Save();
        Check(service.ReadProgress(opened.DocumentId, DateOnly.FromDateTime(DateTime.Today)).Words == 0, "备注与场景不进入书籍字数");

        var rubyChapter = service.CreateBook("注音", null);
        var rubyBody = new BlockBody([new TextSpan("甲"), new RubySpan("归墟", "guī xū", true),
            new CommentSpan("ruby-comment", "锚点"), new TextSpan("乙")]);
        var rubyBlock = service.AddBlock(rubyChapter.DocumentId, rubyChapter.ChapterId, "a0", new(BlockKind.Paragraph, rubyBody));
        rubyChapter = service.OpenChapter(rubyChapter.DocumentId, rubyChapter.ChapterId);
        var rubyEditor = new ChapterEditor(rubyChapter.Content);
        Reject(() => rubyEditor.Replace(2, 2, "变"), "注音基字内部暂不编辑");
        Reject(() => rubyEditor.Replace(1, 3, ""), "保守拒绝删除已有注音单元");
        rubyEditor.Replace(3, 3, "新");
        service.SaveChapter(rubyChapter, rubyChapter.Revision, rubyEditor.Capture());
        var rubyRoundTrip = service.ReadCurrent(rubyChapter.DocumentId).Single(b => b.Id == rubyBlock.Id).Body;
        Check(rubyRoundTrip.Plain == "甲归墟新乙" && !rubyRoundTrip.Plain.Contains("gu") &&
              BlockBody.Parse(rubyRoundTrip.Json).Spans.Any(s => s is RubySpan { Base: "归墟", Rt: "guī xū", Italic: true }),
            "编辑注音边界不得污染正文或丢掉注音");
        var anchor = new ChapterEditor(new([new ChapterParagraph("id", "a0", "甲乙丙")]));
        anchor.AddComment(1, 1, "靠前");
        anchor.AddComment(2, 2, "将删");
        anchor.Replace(1, 2, "新");
        Check(anchor.Content.Paragraphs[0].Marks.Single().Mark is CommentMark { Text: "靠前" }, "删除区间左开右闭");
        anchor.ToggleStyle(0, 3, TextStyle.Underline);
        Check(anchor.Content.Paragraphs[0].Marks.Single(m => m.Mark is CommentMark).Start == 0, "施加格式时吸附已有锚点");
        Console.WriteLine($"PASS: {count} rich writing checks");
    }
}

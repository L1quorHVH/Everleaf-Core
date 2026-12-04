using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;
using Everleaf.Core.Services;
using Microsoft.Data.Sqlite;

internal static class ExportChecks
{
    internal static void Run(string directory)
    {
        var checks = 0;
        void Check(bool pass, string description)
        {
            if (!pass) throw new InvalidOperationException(description);
            checks++;
        }

        var path = Path.Combine(directory, "export.db");
        var service = new ManuscriptService(path);
        var book = service.CreateBook("风雨集", null);
        service.CreateBook("另一本", null);
        var vol = service.CreateOutlineEntry(book.DocumentId, null, BlockKind.Volume, "上卷");
        var section = service.CreateOutlineEntry(book.DocumentId, vol.Id, BlockKind.Chapter, "第二章");
        section = service.EditOutlineEntry(book.DocumentId, section.Id, section.Sequence, "第二章", "章节摘要", ["情节点甲"]);
        var paragraph = service.AddBlock(book.DocumentId, section.Id, "a1", new(BlockKind.Paragraph,
            new BlockBody([new TextSpan("雨停", TextStyle.Bold), new TextSpan("片刻", TextStyle.Dot), new BreakSpan(),
                new RubySpan("夜", "yè", true), new CommentSpan("anchor", "作者批注")])));
        service.AddBlock(book.DocumentId, section.Id, "a2", new(BlockKind.Note, BlockBody.FromText("作者备注正文")));
        service.AddBlock(book.DocumentId, section.Id, "a3", new(BlockKind.SceneBreak, BlockBody.Empty));
        service.AddBlock(book.DocumentId, section.Id, "a4", new(BlockKind.Letter, BlockBody.FromText("书信")));
        service.AddBlock(book.DocumentId, section.Id, "a5", new(BlockKind.Poem, BlockBody.FromText("短诗")));
        service.AddBlock(book.DocumentId, section.Id, "a6", new(BlockKind.Title, BlockBody.FromText("小标题")));
        var trash = service.AddBlock(book.DocumentId, section.Id, "a7", new(BlockKind.Paragraph, BlockBody.FromText("回收站旧文")));
        service.DeleteBlock(book.DocumentId, trash.Id, trash.Sequence);

        var posting = service.PrepareBookExport(book.DocumentId, section.Id);
        var text = posting.ToText();
        Check(text.IndexOf("第一章", StringComparison.Ordinal) < text.IndexOf("上卷", StringComparison.Ordinal) &&
            text.IndexOf("上卷", StringComparison.Ordinal) < text.IndexOf("第二章", StringComparison.Ordinal), "整书按卷章层级和分数索引排序");
        Check(text.Contains("雨停片刻\r\n夜") && text.Contains("＊　＊　＊\r\n书信\r\n短诗\r\n小标题"), "段型与软换行进入正文");
        Check(new[] { "另一本", "章节摘要", "作者备注正文", "作者批注", "回收站旧文", "yè" }.All(word => !text.Contains(word)), "投稿 TXT 过滤私有内容和其他作品");
        var version = service.ReadVersions(book.DocumentId).Single();
        Check(version.Note == "导出前" && service.ReadVersionContent(book.DocumentId, version.Id).Blocks.Any(b => b.Id == paragraph.Id),
            "从与导出一致的版点读取");

        foreach (var pack in StylePack.Presets)
        {
            var docx = Path.Combine(directory, $"{pack.Name}.docx");
            using (var output = File.Create(docx)) DocxExport.Write(posting, pack, output);
            using var document = WordprocessingDocument.Open(docx, false);
            var errors = new OpenXmlValidator().Validate(document).Select(error => error.Description).ToArray();
            Check(errors.Length == 0, $"{pack.Name} 的 OpenXML 校验失败：{string.Join(" | ", errors)}");
            var body = document.MainDocumentPart!.Document!.Body!;
            var normal = body.Elements<Paragraph>().Single(p => p.InnerText.StartsWith("雨停", StringComparison.Ordinal));
            var letter = body.Elements<Paragraph>().Single(p => p.InnerText == "书信");
            Check(normal.ParagraphProperties?.Indentation?.FirstLineChars?.Value == pack.BodyIndent * 100 &&
                normal.ParagraphProperties?.SpacingBetweenLines?.Line?.Value == pack.Line.ToString() &&
                normal.Descendants<RunFonts>().First().EastAsia?.Value == pack.EastAsia &&
                letter.ParagraphProperties?.Indentation?.FirstLineChars?.Value == 0, $"{pack.Name} 的中文字体、字符缩进和行距");
            Check(body.Descendants<Ruby>().Single().RubyBase!.InnerText == "夜" &&
                body.Descendants<Ruby>().Single().RubyContent!.InnerText == "yè" &&
                body.Descendants<Emphasis>().Single().Val!.Value == EmphasisMarkValues.Dot &&
                body.Descendants<Break>().Any(b => b.Type?.Value == BreakValues.Page) == pack.ChapterPageBreak &&
                document.MainDocumentPart!.FooterParts.Any() == pack.NumberPages, $"{pack.Name} 的注音、着重号、分页和页码");
            Check(!body.InnerText.Contains("作者备注正文") && !body.InnerText.Contains("作者批注"), "DOCX 投稿过滤");
        }

        var archive = Path.Combine(directory, "Everleaf-全部数据.zip");
        using (var output = File.Create(archive)) service.ExportOpenArchive(output);
        using (var zip = ZipFile.OpenRead(archive))
        {
            string Read(string name)
            {
                using var content = new StreamReader(zip.GetEntry(name)!.Open());
                return content.ReadToEnd();
            }

            var openText = Read($"作品/{book.DocumentId}.txt");
            Check(new[] { "章节摘要", "作者备注正文", "作者批注", "情节点甲", "yè" }.All(openText.Contains), "开放格式保留辅助写作信息");
            Check(Read("data/blocks.jsonl").Contains("回收站旧文") && Read("data/bodies.jsonl").Contains("回收站旧文") &&
                Read("data/block_versions.jsonl").Contains(trash.Id), "回收站和历史的内容与引用可独立读取");
        }

        using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            conn.Open();
            using var command = conn.CreateCommand();
            command.CommandText = "UPDATE meta SET value='3' WHERE key='schema_version'";
            command.ExecuteNonQuery();
        }
        var readOnly = new ManuscriptService(path);
        Check(readOnly.IsReadOnly && readOnly.PrepareBookExport(book.DocumentId).ToText() == text &&
            readOnly.ReadVersions(book.DocumentId).Length == 1, "只读导出不创建版本");
        Console.WriteLine($"PASS: {checks} export checks");
    }
}

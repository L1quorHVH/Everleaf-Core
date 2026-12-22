using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Everleaf.Core.Domain;

namespace Everleaf.Core.Export;

public static class DocxExport
{
    public static void Write(BookExport book, StylePack pack, Stream output)
    {
        using var file = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document);
        file.PackageProperties.Title = XmlText(book.Title);
        var main = file.AddMainDocumentPart();
        var body = new Body();
        main.Document = new Document(body);
        main.AddNewPart<DocumentSettingsPart>().Settings = new Settings(new Compatibility(new DoNotExpandShiftReturn()));
        var title = ParagraphFor(BlockKind.Document, BlockBody.FromText(book.Title), new(), pack, false);
        // Identify our cover paragraph so an importer can distinguish it from an author's preface.
        title.InsertAfter(new BookmarkStart { Name = "EverleafBookTitle", Id = "0" }, title.ParagraphProperties);
        title.Append(new BookmarkEnd { Id = "0" });
        body.Append(title);

        var seenChapter = false;
        var hasBody = false;
        var followsVolume = false;
        foreach (var block in book.InOrder())
        {
            if (block.Kind is BlockKind.Document or BlockKind.Note) continue;
            var attributes = BlockAttributes.FromJson(block.AttributesJson);
            // 卷名和卷首章共用新页，避免卷名独自留在上一页。
            var startsSection = block.Kind == BlockKind.Volume || block.Kind == BlockKind.Chapter && !followsVolume;
            var newPage = startsSection && pack.ChapterPageBreak && (seenChapter || hasBody);
            body.Append(ParagraphFor(block.Kind, BlockBody.Parse(block.Body.Json), attributes, pack, newPage));
            seenChapter |= block.Kind == BlockKind.Chapter;
            hasBody |= block.Kind.IsWritingBlock() && (block.Body.Plain.Length > 0 || block.Kind == BlockKind.SceneBreak);
            followsVolume = block.Kind == BlockKind.Volume;
        }

        var section = new SectionProperties();
        if (pack.ShowHeader)
        {
            var header = main.AddNewPart<HeaderPart>();
            header.Header = new Header(new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                TextRun(book.Title, TextStyle.Plain, pack, pack.BodySize, heading: false)));
            section.Append(new HeaderReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(header) });
        }
        if (pack.NumberPages)
        {
            var footer = main.AddNewPart<FooterPart>();
            footer.Footer = new Footer(new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                new SimpleField(TextRun("1", TextStyle.Plain, pack, pack.BodySize, heading: false)) { Instruction = " PAGE " }));
            section.Append(new FooterReference { Type = HeaderFooterValues.Default, Id = main.GetIdOfPart(footer) });
        }
        section.Append(new PageSize { Width = pack.PaperWidth, Height = pack.PaperHeight },
            new PageMargin { Top = pack.Top, Bottom = pack.Bottom, Left = pack.Left, Right = pack.Right,
                Header = pack.HeaderOffset, Footer = pack.FooterOffset, Gutter = 0U });
        body.Append(section);
        main.Document.Save();
    }

    private static Paragraph ParagraphFor(BlockKind kind, BlockBody content, BlockAttributes attributes, StylePack pack, bool newPage)
    {
        var heading = kind is BlockKind.Document or BlockKind.Volume or BlockKind.Chapter or BlockKind.Title;
        var size = kind switch
        {
            BlockKind.Document => pack.BookSize,
            BlockKind.Volume => pack.VolumeSize,
            BlockKind.Chapter => pack.ChapterSize,
            BlockKind.Title => pack.SubtitleSize,
            _ => pack.BodySize
        };
        var alignment = attributes.Align ?? (kind switch
        {
            BlockKind.Document or BlockKind.Volume or BlockKind.SceneBreak => "center",
            BlockKind.Chapter or BlockKind.Title or BlockKind.Letter or BlockKind.Poem => "left",
            _ => pack.Align
        });
        var indent = kind is BlockKind.Letter or BlockKind.Poem ? 0 : attributes.IndentChars ?? (kind == BlockKind.Paragraph ? pack.BodyIndent : 0);
        var before = attributes.SpaceBefore is { } pre ? ToSpacing(size, pack.Line, pre) : heading ? pack.HeadingBefore : 0;
        var after = attributes.SpaceAfter is { } post ? ToSpacing(size, pack.Line, post) : heading ? pack.HeadingAfter : pack.After;
        var properties = new ParagraphProperties();
        if (heading) properties.Append(new KeepNext());
        properties.Append(new SpacingBetweenLines { Before = Number(before), After = Number(after), Line = Number(pack.Line), LineRule = LineSpacingRuleValues.Auto });
        properties.Append(new Indentation { FirstLineChars = checked(indent * 100), FirstLine = Number((long)indent * size * 10),
            Left = kind == BlockKind.Letter ? Number(pack.LetterInset) : "0" });
        properties.Append(new Justification { Val = alignment switch
        {
            "center" => JustificationValues.Center, "right" => JustificationValues.Right, "both" => JustificationValues.Both, _ => JustificationValues.Left
        } });
        var level = kind switch { BlockKind.Volume => 0, BlockKind.Chapter => 1, BlockKind.Title => 2, _ => -1 };
        if (level >= 0) properties.Append(new OutlineLevel { Val = level });
        var paragraph = new Paragraph(properties);
        if (attributes.PageBreakBefore ?? newPage) paragraph.Append(new Run(new Break { Type = BreakValues.Page }));
        if (kind == BlockKind.SceneBreak) paragraph.Append(TextRun(pack.Scene, TextStyle.Plain, pack, size, heading: false));
        else foreach (var span in content.Spans)
        {
            switch (span)
            {
                case TextSpan text:
                    paragraph.Append(TextRun(text.Value, heading && text.Style == TextStyle.Plain ? TextStyle.Bold : text.Style, pack, size, heading));
                    break;
                case BreakSpan:
                    paragraph.Append(new Run(new Break()));
                    break;
                case RubySpan ruby:
                    paragraph.Append(new Run(new Ruby(
                        new RubyProperties(new RubyAlign { Val = RubyAlignValues.Center },
                            new PhoneticGuideTextFontSize { Val = Number(pack.RubySize) }, new PhoneticGuideRaise { Val = checked((short)pack.RubyRaise) },
                            new PhoneticGuideBaseTextSize { Val = Number(size) }, new LanguageId { Val = "zh-CN" }),
                        new RubyContent(TextRun(ruby.Rt, TextStyle.Plain, pack, pack.RubySize, heading: false)),
                        new RubyBase(TextRun(ruby.Base, ruby.Italic ? TextStyle.Italic : TextStyle.Plain, pack, size, heading)))));
                    break;
                // 投稿正文忽略零宽批注。开放格式导出保留作者批注与注音。
            }
        }
        return paragraph;
    }

    private static long ToSpacing(int size, int line, int halfLines) => (long)size * 10 * line * halfLines / 480;

    private static Run TextRun(string value, TextStyle style, StylePack pack, int size, bool heading)
    {
        var properties = new RunProperties
        {
            RunFonts = new RunFonts { Ascii = pack.Western, HighAnsi = pack.Western, EastAsia = heading ? pack.HeadingFont : pack.EastAsia },
            FontSize = new FontSize { Val = Number(size) }, FontSizeComplexScript = new FontSizeComplexScript { Val = Number(size) },
            Languages = new Languages { Val = "en-US", EastAsia = "zh-CN" }
        };
        switch (style)
        {
            case TextStyle.Bold: properties.Bold = new Bold(); break;
            case TextStyle.Italic: properties.Italic = new Italic(); break;
            case TextStyle.Underline: properties.Underline = new Underline { Val = UnderlineValues.Single }; break;
            case TextStyle.Dot: properties.Emphasis = new Emphasis { Val = EmphasisMarkValues.Dot }; break;
        }
        var run = new Run(properties);
        var text = XmlText(value).ReplaceLineEndings("\n");
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\t' or '\n')) continue;
            if (i > start) run.Append(new Text(text[start..i]) { Space = SpaceProcessingModeValues.Preserve });
            run.Append(text[i] == '\t' ? new TabChar() : new Break() as OpenXmlElement);
            start = i + 1;
        }
        if (start < text.Length) run.Append(new Text(text[start..]) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static string XmlText(string value)
    {
        var result = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            // Word XML 无法存放这些控制字符。原始字符仍保留在 TXT 和完整导出中。
            if (rune.Value is < 32 and not (9 or 10 or 13) or 0xfffe or 0xffff) result.Append('\uFFFD');
            else result.Append(rune.ToString());
        }
        return result.ToString();
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}

using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Everleaf.Application;

/// <summary>Import a plain-text projection without opening external relationships or extracting files.</summary>
public static class ManuscriptImport
{
    public static PlainTextImport Parse(byte[] bytes, string filename, TextFileEncoding encoding = TextFileEncoding.Auto, bool split = true)
    {
        if (bytes.Length > PlainTextImport.MaxBytes) throw new InvalidDataException("文件超过 16 MiB。");
        switch (Path.GetExtension(filename).ToLowerInvariant())
        {
            case ".txt": return PlainTextImport.Parse(bytes, encoding, split);
            case ".md": case ".markdown":
                var raw = PlainTextImport.Parse(bytes, encoding, false);
                if (!split) return raw;
                return Chapters(Markdown(raw.Chapters.Single().Paragraphs), raw.Encoding, true);
            case ".docx":
                try { return Chapters(WordParagraphs(bytes, split), TextFileEncoding.Utf8, split); }
                catch (Exception ex) when (ex is XmlException or IOException or ArgumentException or InvalidOperationException)
                { throw new InvalidDataException("无法读取 Word 正文，请检查 DOCX 文件或另存为无密码文档。", ex); }
            default: throw new InvalidDataException("支持 TXT、Markdown 和 DOCX 文件。");
        }
    }

    private enum Part { Text, Chapter, Volume, Title }
    private static IEnumerable<(string Text, Part Kind)> Markdown(ImmutableArray<string> lines)
    {
        char fence = '\0';
        int size = 0;
        foreach (var original in lines)
        {
            var line = original.TrimStart(' ');
            if (line.Length > 0 && original.Length - line.Length <= 3 && line[0] is '`' or '~')
            {
                int n = 1;
                while (n < line.Length && line[n] == line[0]) n++;
                if (n >= 3 && fence == '\0') { fence = line[0]; size = n; }
                else if (fence == line[0] && n >= size && line[n..].Trim().Length == 0) fence = '\0';
            }
            if (fence == '\0' && original.Length - line.Length <= 3)
            {
                int count = 0;
                while (count < line.Length && line[count] == '#') count++;
                if (count is 1 or 2 && count < line.Length && char.IsWhiteSpace(line[count]))
                {
                    var title = line[count..].Trim();
                    var clean = title.TrimEnd('#');
                    if (clean.Length > 0 && char.IsWhiteSpace(clean[^1])) title = clean.TrimEnd();
                    if (title.Length > 0) { yield return (title, Part.Chapter); continue; }
                }
            }
            yield return (original, Part.Text);
        }
    }

    private static string? HeadingLevel(string? name) => name?.Replace(" ", "").ToLowerInvariant() switch
    {
        "heading1" or "标题1" => "0",
        "heading2" or "标题2" => "1",
        _ => null
    };

    private static Dictionary<string, string?> WordStyles(ZipArchive zip, XNamespace w)
    {
        var levels = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (zip.GetEntry("word/styles.xml") is not { } styles) return levels;
        const int limit = 4 * 1024 * 1024;
        if (styles.Length > limit) throw new InvalidDataException("Word 样式表超过 4 MiB，请关闭分章后重试。");
        using var stream = styles.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit
        });
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "style" || xml.NamespaceURI != w.NamespaceName) continue;
            using var subtree = xml.ReadSubtree();
            var style = XElement.Load(subtree);
            if ((string?)style.Attribute(w + "type") != "paragraph" || (string?)style.Attribute(w + "styleId") is not { } id) continue;
            var level = (string?)style.Element(w + "pPr")?.Element(w + "outlineLvl")?.Attribute(w + "val")
                ?? HeadingLevel((string?)style.Element(w + "name")?.Attribute(w + "val")) ?? HeadingLevel(id);
            if (level != null) levels[id] = level;
            else if ((string?)style.Element(w + "basedOn")?.Attribute(w + "val") is { } parent) parents[id] = parent;
        }
        // Resolve each chain once. A circular or missing base style defaults to body text.
        foreach (var id in parents.Keys)
        {
            if (levels.ContainsKey(id)) continue;
            var chain = new HashSet<string>(StringComparer.Ordinal);
            var current = id;
            while (!levels.ContainsKey(current) && parents.TryGetValue(current, out var parent) && chain.Add(current))
                current = parent;
            var level = levels.GetValueOrDefault(current) ?? HeadingLevel(current);
            foreach (var item in chain) levels[item] = level;
        }
        return levels;
    }

    private static IEnumerable<(string Text, Part Kind)> WordParagraphs(byte[] bytes, bool split)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        if (zip.Entries.Count > 10000) throw new InvalidDataException("DOCX 内部文件过多。");
        var main = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("未找到 Word 主文档。");
        const int limit = 32 * 1024 * 1024;
        if (main.Length > limit) throw new InvalidDataException("DOCX 解压后的正文超过 32 MiB。");
        using var stream = main.Open();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit
        });
        xml.MoveToContent();
        XNamespace w = xml.NamespaceURI;
        if (xml.LocalName != "document" || w.NamespaceName is not ("http://schemas.openxmlformats.org/wordprocessingml/2006/main" or
            "http://purl.oclc.org/ooxml/wordprocessingml/main")) throw new InvalidDataException("Word 主文档格式无效。");
        var levels = split ? WordStyles(zip, w) : null;
        bool everleaf = false;
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "p" || xml.NamespaceURI != w.NamespaceName) continue;
            using var reader = xml.ReadSubtree();
            var p = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            var props = p.Element(w + "pPr");
            var level = (string?)props?.Element(w + "outlineLvl")?.Attribute(w + "val");
            var style = (string?)props?.Element(w + "pStyle")?.Attribute(w + "val");
            if (style != null && levels != null) level ??= levels.GetValueOrDefault(style) ?? HeadingLevel(style);
            var title = level is "0" or "1";
            var value = new StringBuilder();
            foreach (var e in p.Descendants())
            {
                if (e.Name.Namespace != w || e.Name.LocalName is not ("t" or "tab" or "br" or "cr")) continue;
                if (e.Ancestors().Any(a => a.Name == w + "del" || a.Name == w + "moveFrom" || a.Name == w + "rt")) continue;
                if (e.Name.LocalName == "br" && (string?)e.Attribute(w + "type") == "page") continue;
                value.Append(e.Name.LocalName switch { "t" => e.Value, "tab" => "\t", _ => "\n" });
            }
            var line = value.ToString();
            var kind = title && line.Trim().Length > 0 && !line.Contains('\n') ? Part.Chapter : Part.Text;
            if (p.Elements(w + "bookmarkStart").Any(b => (string?)b.Attribute(w + "name") == "EverleafBookTitle"))
            { everleaf = true; kind = Part.Title; }
            else if (everleaf && kind == Part.Chapter && level == "0") kind = Part.Volume;
            yield return (line, kind);
        }
    }

    private static PlainTextImport Chapters(IEnumerable<(string Text, Part Kind)> source, TextFileEncoding encoding, bool split)
    {
        var chapters = ImmutableArray.CreateBuilder<ImportedChapter>();
        var paragraphs = ImmutableArray.CreateBuilder<string>();
        string? title = null;
        var text = new StringBuilder();
        int count = 0;
        string? volume = null;
        bool newVolume = false;
        void Commit(string name)
        {
            chapters.Add(new(name, paragraphs.ToImmutable()) { Volume = volume, StartsVolume = newVolume });
            paragraphs.Clear(); newVolume = false;
        }
        foreach (var (line, part) in source)
        {
            if (++count > 100000 || text.Length + line.Length > PlainTextImport.MaxBytes) throw new InvalidDataException("文档过长，请分文件导入。");
            if (count > 1) text.Append('\n');
            text.Append(line);
            if (split && part == Part.Title && count == 1) continue;
            if (split && part == Part.Volume)
            {
                if (title != null || paragraphs.Count > 0) Commit(title ?? "前言");
                volume = line.Trim(); newVolume = true; title = null;
                continue;
            }
            if (split && part == Part.Chapter)
            {
                if (title != null || paragraphs.Count > 0) Commit(title ?? "前言");
                title = line.Trim();
            }
            else paragraphs.Add(line);
        }
        if (text.Length == 0 || string.IsNullOrWhiteSpace(text.ToString())) throw new InvalidDataException("文件中没有可导入的文字。");
        Commit(title ?? "第一章");
        int n = Math.Min(1800, text.Length);
        if (char.IsHighSurrogate(text[n - 1])) n--;
        return new(encoding, chapters.ToImmutable(), text.ToString(0, n), text.Length);
    }
}

using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;

namespace Everleaf.Application;

public enum TextFileEncoding { Auto, Utf8, Gb18030, Utf16LE, Utf16BE }

/// <summary>Build a read-only preview before asking a workspace to create a book.</summary>
public sealed partial record PlainTextImport(TextFileEncoding Encoding, ImmutableArray<ImportedChapter> Chapters,
    string Preview, int Characters)
{
    public const int MaxBytes = 16 * 1024 * 1024;

    [GeneratedRegex(@"^第[ 　]*[0-9０-９零〇一二三四五六七八九十百千万两]+[ 　]*[章回节](?:$|[\s：:、·.—-].*)$", RegexOptions.NonBacktracking)]
    private static partial Regex Heading();

    public static PlainTextImport Parse(ReadOnlySpan<byte> bytes, TextFileEncoding encoding = TextFileEncoding.Auto, bool split = true)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("请选择不超过 16 MiB 的 TXT 文件。");
        if (bytes.StartsWith(System.Text.Encoding.UTF32.Preamble) || bytes.StartsWith(new UTF32Encoding(true, true).Preamble))
            throw new InvalidDataException("请将 UTF-32 文件另存为 UTF-8 后再导入。");
        var bom = bytes.StartsWith(System.Text.Encoding.UTF8.Preamble) ? TextFileEncoding.Utf8 :
            bytes.StartsWith(System.Text.Encoding.Unicode.Preamble) ? TextFileEncoding.Utf16LE :
            bytes.StartsWith(System.Text.Encoding.BigEndianUnicode.Preamble) ? TextFileEncoding.Utf16BE : TextFileEncoding.Auto;
        if (bom != TextFileEncoding.Auto)
        {
            if (encoding != TextFileEncoding.Auto && encoding != bom) throw new InvalidDataException("文件带有编码标记，请选择自动识别。");
            encoding = bom;
            bytes = bytes[(bom == TextFileEncoding.Utf8 ? 3 : 2)..];
        }

        string text;
        try
        {
            if (encoding == TextFileEncoding.Auto)
            {
                try { text = new UTF8Encoding(false, true).GetString(bytes); encoding = TextFileEncoding.Utf8; }
                catch (DecoderFallbackException) { text = Chinese().GetString(bytes); encoding = TextFileEncoding.Gb18030; }
            }
            else text = encoding switch
            {
                TextFileEncoding.Utf8 => new UTF8Encoding(false, true).GetString(bytes),
                TextFileEncoding.Gb18030 => Chinese().GetString(bytes),
                TextFileEncoding.Utf16LE or TextFileEncoding.Utf16BE =>
                    new UnicodeEncoding(encoding == TextFileEncoding.Utf16BE, false, true).GetString(bytes),
                _ => throw new ArgumentOutOfRangeException(nameof(encoding))
            };
        }
        catch (DecoderFallbackException e) { throw new InvalidDataException("无法按所选编码读取，请切换编码或另存为 UTF-8。", e); }
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("文件没有可导入的正文。");
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("检测到非文本内容，请检查文件格式和编码。");
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.AsSpan().Count('\n') >= 100_000) throw new InvalidDataException("单次最多导入 10 万行，请分文件导入。");
        var chapters = ImmutableArray.CreateBuilder<ImportedChapter>();
        var lines = ImmutableArray.CreateBuilder<string>();
        string? title = null;
        foreach (var line in text.Split('\n'))
        {
            if (split && line.Length <= 100 && Heading().IsMatch(line.Trim()))
            {
                if (title != null || lines.Count != 0) Commit(title ?? "前言");
                title = line.Trim();
            }
            else lines.Add(line);
        }
        Commit(title ?? "第一章");
        var excerpt = Math.Min(1800, text.Length);
        if (char.IsHighSurrogate(text[excerpt - 1])) excerpt--;
        return new(encoding, chapters.ToImmutable(), text[..excerpt], text.Length);

        void Commit(string name)
        {
            chapters.Add(new(name, lines.ToImmutable()));
            lines.Clear();
        }
    }

    private static System.Text.Encoding Chinese() =>
        CodePagesEncodingProvider.Instance.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        ?? throw new InvalidDataException("当前环境无法读取 GB18030，请另存为 UTF-8。");
}

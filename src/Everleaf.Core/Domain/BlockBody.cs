using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Everleaf.Core.Domain;

public enum TextStyle { Plain, Bold, Italic, Underline, Dot }
public abstract record InlineSpan;
public sealed record TextSpan(string Value, TextStyle Style = TextStyle.Plain) : InlineSpan;
public sealed record RubySpan(string Base, string Rt, bool Italic = false) : InlineSpan;
public sealed record BreakSpan : InlineSpan;
public sealed record CommentSpan(string Id, string Text) : InlineSpan;
public sealed record BodyEvaluation(string Json, string Hash, string Plain, int WordCount, int CharCount);

/// <summary>v1 段内 AST 的规范化快照。投影、字数与哈希始终由同一次求值生成。</summary>
public sealed class BlockBody
{
    public ImmutableArray<InlineSpan> Spans { get; }
    public static BlockBody Empty { get; } = new([]);
    public static BlockBody FromText(string text) => new([new TextSpan(text)]);

    public BlockBody(IEnumerable<InlineSpan> spans)
    {
        var normalized = new List<InlineSpan>();
        void Append(InlineSpan span)
        {
            if (span is TextSpan { Value.Length: 0 }) return;
            if (span is TextSpan current && normalized.LastOrDefault() is TextSpan previous && current.Style == previous.Style)
                normalized[^1] = previous with { Value = previous.Value + current.Value };
            else normalized.Add(span);
        }
        foreach (var span in spans)
        {
            switch (span)
            {
                case TextSpan text:
                    CanonicalJson.ValidateText(text.Value);
                    if (!Enum.IsDefined(text.Style)) throw new ArgumentException("未知文字格式。");
                    var lines = text.Value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (i > 0) Append(new BreakSpan());
                        Append(new TextSpan(lines[i], text.Style));
                    }
                    break;
                case RubySpan ruby:
                    CanonicalJson.ValidateText(ruby.Base);
                    CanonicalJson.ValidateText(ruby.Rt);
                    if (ruby.Base.Length == 0 || ruby.Base.ContainsAnyLineBreak())
                        throw new ArgumentException("注音基字必须为同一段内的连续非空文字。");
                    Append(ruby);
                    break;
                case CommentSpan comment:
                    CanonicalJson.ValidateText(comment.Id);
                    CanonicalJson.ValidateText(comment.Text);
                    if (string.IsNullOrWhiteSpace(comment.Id)) throw new ArgumentException("批注必须有稳定 ID。");
                    Append(comment);
                    break;
                case BreakSpan: Append(span); break;
                default: throw new ArgumentException("不支持的 span 类型。");
            }
        }
        Spans = normalized.ToImmutableArray();
    }

    public BodyEvaluation Evaluate()
    {
        var plain = new StringBuilder();
        var spans = new List<Dictionary<string, object?>>();
        foreach (var span in Spans)
        {
            Dictionary<string, object?> fields;
            switch (span)
            {
                case TextSpan text:
                    fields = new() { ["type"] = StyleName(text.Style), ["value"] = text.Value };
                    plain.Append(text.Value);
                    break;
                case RubySpan ruby:
                    fields = new() { ["type"] = "ruby", ["base"] = ruby.Base, ["rt"] = ruby.Rt };
                    if (ruby.Italic) fields["italic"] = true; // false 与省略归一，避免等价内容不同哈希。
                    plain.Append(ruby.Base);
                    break;
                case CommentSpan comment:
                    fields = new() { ["type"] = "comment", ["id"] = comment.Id, ["text"] = comment.Text };
                    break;
                default:
                    fields = new() { ["type"] = "break" };
                    plain.Append('\n');
                    break;
            }
            spans.Add(fields);
        }
        var json = CanonicalJson.Serialize(new { v = 1, spans });
        var projected = plain.ToString();
        var (words, characters) = WordCounter.Count(projected);
        return new(json, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant(), projected, words, characters);
    }

    public static BlockBody Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        ValidateFields(root, "v", "spans");
        if (root.GetProperty("v").GetInt32() != 1) throw new NotSupportedException("请升级应用以读取此正文版本。");
        var spans = new List<InlineSpan>();
        foreach (var span in root.GetProperty("spans").EnumerateArray())
        {
            var type = span.GetProperty("type").GetString();
            switch (type)
            {
                case "ruby":
                    ValidateFields(span, "type", "base", "rt", "italic");
                    spans.Add(new RubySpan(span.GetProperty("base").GetString()!, span.GetProperty("rt").GetString()!,
                        span.TryGetProperty("italic", out var italic) && italic.GetBoolean()));
                    break;
                case "comment":
                    ValidateFields(span, "type", "id", "text");
                    spans.Add(new CommentSpan(span.GetProperty("id").GetString()!, span.GetProperty("text").GetString()!));
                    break;
                case "break": ValidateFields(span, "type"); spans.Add(new BreakSpan()); break;
                case "text" or "strong" or "em" or "u" or "dot":
                    ValidateFields(span, "type", "value");
                    spans.Add(new TextSpan(span.GetProperty("value").GetString()!, ParseStyle(type)));
                    break;
                default: throw new NotSupportedException($"未知 span 类型：{type}");
            }
        }
        return new(spans);
    }

    internal static string StyleName(TextStyle style) => style switch
    {
        TextStyle.Plain => "text", TextStyle.Bold => "strong", TextStyle.Italic => "em",
        TextStyle.Underline => "u", TextStyle.Dot => "dot", _ => throw new ArgumentException("未知格式。")
    };
    private static TextStyle ParseStyle(string style) => style switch
    {
        "strong" => TextStyle.Bold, "em" => TextStyle.Italic, "u" => TextStyle.Underline,
        "dot" => TextStyle.Dot, _ => TextStyle.Plain
    };
    private static void ValidateFields(JsonElement element, params string[] allowed)
    {
        var names = element.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Distinct().Count() != names.Length || names.Except(allowed).Any())
            throw new ArgumentException("AST 包含重复键或未知字段，不能静默丢弃。");
    }
}

internal static class TextExtensions
{
    internal static bool ContainsAnyLineBreak(this string text) => text.IndexOfAny(['\r', '\n']) >= 0;
}

public static class WordCounter
{
    public static (int Words, int Characters) Count(string plain) => Count(plain.AsSpan());

    public static (int Words, int Characters) Count(ReadOnlySpan<char> plain)
    {
        var words = 0;
        var characters = 0;
        var asciiRun = false;
        foreach (var rune in plain.EnumerateRunes())
        {
            if (rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value))
            {
                if (!asciiRun) words++;
                characters++;
                asciiRun = true;
                continue;
            }
            asciiRun = false;
            if (IsHan(rune.Value)) { words++; characters++; }
            else if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.ConnectorPunctuation or
                     UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or
                     UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or
                     UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation) words++;
        }
        return (words, characters);
    }

    private static bool IsHan(int value) => value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
        or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x2FA1F or >= 0x30000 and <= 0x323AF;
}

public static class EntityIds
{
    public static string New() => Ulid.NewUlid().ToString();
}

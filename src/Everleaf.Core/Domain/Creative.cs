using System.Collections.Immutable;

namespace Everleaf.Core.Domain;

public enum CreativeKind { Character, Setting, Clue }
public enum ReferenceRole { Mention, Plant, Advance, Resolve }
public sealed record CreativeCard(string Id, string DocumentId, CreativeKind Kind, string Name, string Category,
    string Aliases, string Description, string Detail, string? PlannedChapter, ImmutableArray<string> Links,
    ImmutableArray<ManuscriptReference> References, long Revision = 0);

public sealed record DailyWriting(DateOnly Date, string DocumentId, string Title, long Net);
public sealed record ReferencePosition(string ChapterId, int Start, int End);

/// <summary>Stable paragraph anchors. Never infer a new owner from identical wording in a copy.</summary>
public sealed record ManuscriptReference(string DocumentId, string ChapterId, string ParagraphId, string LastParagraphId,
    int Offset, string Quote, string Before, string After, ReferenceRole Role)
{
    public bool Repeated { get; init; }

    public static ManuscriptReference Capture(string doc, string chapter, ChapterContent content, int a, int b, ReferenceRole role)
    {
        int start = Math.Min(a,b), end = Math.Max(a,b);
        string text = content.Text;
        if (start < 0 || end > text.Length || start == end || char.IsLowSurrogate(text[start]) ||
            end < text.Length && char.IsLowSurrogate(text[end]) || string.IsNullOrWhiteSpace(text[start..end]))
            throw new ArgumentException("请选中完整的原文。");
        var left = Math.Max(0, start - 20);
        if (char.IsLowSurrogate(text[left])) left--;
        var right = Math.Min(text.Length, end + 20);
        if (right < text.Length && char.IsLowSurrogate(text[right])) right++;
        int index = 0, origin = 0;
        var paragraphs = content.Paragraphs;
        while (origin + paragraphs[index].Text.Length < start)
            origin += paragraphs[index++].Text.Length + 1;
        int last = index, cursor = origin;
        while (cursor + paragraphs[last].Text.Length < end)
            cursor += paragraphs[last++].Text.Length + 1;
        // Neighbouring paragraphs may move independently when the chapter is split.
        left = Math.Max(left, origin);
        right = Math.Min(right, cursor + paragraphs[last].Text.Length);
        return new(doc, chapter, paragraphs[index].Id, paragraphs[last].Id, start - origin,
            text[start..end], text[left..start], text[end..right], role)
        {
            Repeated = text.AsSpan(origin, cursor + paragraphs[last].Text.Length - origin).IndexOf(text.AsSpan(start,end-start), StringComparison.Ordinal)
                != text.AsSpan(origin, cursor + paragraphs[last].Text.Length - origin).LastIndexOf(text.AsSpan(start,end-start), StringComparison.Ordinal)
        };
    }

    public ReferencePosition? Resolve(string doc, string chapter, ChapterContent content)
    {
        if (doc != DocumentId || string.IsNullOrEmpty(Quote)) return null;
        int origin = 0, limit = -1, last = -1, lastStart = -1;
        foreach (var p in content.Paragraphs)
        {
            if (p.Id == ParagraphId) limit = origin + p.Text.Length;
            if (p.Id == LastParagraphId) { lastStart = origin; last = origin + p.Text.Length; break; }
            origin += p.Text.Length + 1;
        }
        if (limit < 0 || last < limit) return null;
        var first = content.Paragraphs.First(p => p.Id == ParagraphId);
        origin = limit - first.Text.Length;
        string text = content.Text;
        int candidate = -1, contextual = -1, hits = 0, contexts = 0;
        for (int at = origin; at <= limit && at <= last - Quote.Length; at++)
        {
            at = text.IndexOf(Quote, at, last - at, StringComparison.Ordinal);
            if (at < 0 || at > limit) break;
            int end = at + Quote.Length;
            if (end < lastStart) continue;
            candidate = at; hits++;
            if (text.AsSpan(0, at).EndsWith(Before.AsSpan(), StringComparison.Ordinal) &&
                text.AsSpan(end).StartsWith(After.AsSpan(), StringComparison.Ordinal))
            { contextual = at; contexts++; }
        }
        int match = contexts == 1 ? contextual : hits == 1 && !Repeated ? candidate : -1;
        return match < 0 ? null : new(chapter, match, match + Quote.Length);
    }
}

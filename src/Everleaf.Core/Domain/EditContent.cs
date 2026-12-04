using System.Collections.Immutable;
using System.Text;

namespace Everleaf.Core.Domain;

public abstract record Mark;
public sealed record StyleMark(TextStyle Style) : Mark;
public sealed record RubyMark(string Rt, bool Italic = false) : Mark;
public sealed record CommentMark(string Id, string Text) : Mark;
public sealed record MarkRange(int Start, int End, Mark Mark);

/// <summary>β 表示的不可变快照。P1 只提供表示转换，不提前决定注音基字的编辑策略。</summary>
public sealed class EditContent
{
    public string Text { get; }
    public ImmutableArray<MarkRange> Marks { get; }

    public EditContent(string text, IEnumerable<MarkRange> marks)
    {
        CanonicalJson.ValidateText(text);
        if (text.Contains('\r')) throw new ArgumentException("编辑快照只使用 LF 换行。");
        Text = text;
        var ranges = marks.ToArray();
        foreach (var range in ranges)
        {
            if (range.Start < 0 || range.End < range.Start || range.End > text.Length || range.Mark is null)
                throw new ArgumentException("格式区间越界。");
            foreach (var boundary in new[] { range.Start, range.End })
                if (boundary > 0 && boundary < text.Length && char.IsHighSurrogate(text[boundary - 1]) && char.IsLowSurrogate(text[boundary]))
                    throw new ArgumentException("格式区间不能拆开 Unicode 代理对。");
            if (range.Mark is CommentMark && range.Start != range.End || range.Mark is not CommentMark && range.Start == range.End)
                throw new ArgumentException("只有批注允许零宽区间。");
            if (range.Mark is RubyMark && text[range.Start..range.End].ContainsAnyLineBreak())
                throw new ArgumentException("注音不能跨软换行。");
            if (range.Mark is StyleMark style && (!Enum.IsDefined(style.Style) || style.Style == TextStyle.Plain))
                throw new ArgumentException("普通文字无需格式区间。");
            if (range.Mark is not (StyleMark or RubyMark or CommentMark)) throw new ArgumentException("未知格式。");
        }
        var wide = ranges.Where(r => r.Start < r.End).OrderBy(r => r.Start).ToArray();
        for (var i = 1; i < wide.Length; i++)
            if (wide[i].Start < wide[i - 1].End) throw new ArgumentException("字符格式不允许重叠。");
        // B-3：只迁移锚点位置，保留 ID 和批注文字；等距时吸附到起点。
        Marks = ranges.Select(range =>
        {
            if (range.Mark is not CommentMark) return range;
            var covering = wide.FirstOrDefault(r => r.Start < range.Start && range.Start < r.End);
            if (covering is null) return range;
            var position = range.Start - covering.Start <= covering.End - range.Start ? covering.Start : covering.End;
            return range with { Start = position, End = position };
        }).OrderBy(r => r.Start).ThenBy(r => r.End).ToImmutableArray();
    }

    public BlockBody ToBody()
    {
        var spans = new List<InlineSpan>();
        var boundaries = new SortedSet<int> { 0, Text.Length };
        foreach (var mark in Marks) { boundaries.Add(mark.Start); boundaries.Add(mark.End); }
        for (var i = 0; i < Text.Length; i++)
            if (Text[i] == '\n') { boundaries.Add(i); boundaries.Add(i + 1); }
        var points = boundaries.ToArray();
        for (var i = 0; i < points.Length; i++)
        {
            var start = points[i];
            foreach (var anchor in Marks.Where(m => m.Start == start && m.Mark is CommentMark))
            {
                var comment = (CommentMark)anchor.Mark;
                spans.Add(new CommentSpan(comment.Id, comment.Text));
            }
            if (i == points.Length - 1) break;
            var end = points[i + 1];
            var value = Text[start..end];
            var mark = Marks.FirstOrDefault(m => m.Start <= start && m.End >= end && m.Start < m.End)?.Mark;
            spans.Add(value == "\n" ? new BreakSpan() : mark switch
            {
                RubyMark ruby => new RubySpan(value, ruby.Rt, ruby.Italic),
                StyleMark style => new TextSpan(value, style.Style),
                _ => new TextSpan(value)
            });
        }
        return new BlockBody(spans);
    }

    public static EditContent FromBody(BlockBody body)
    {
        var text = new StringBuilder();
        var marks = new List<MarkRange>();
        foreach (var span in body.Spans)
        {
            var start = text.Length;
            switch (span)
            {
                case TextSpan value:
                    text.Append(value.Value);
                    if (value.Style != TextStyle.Plain) marks.Add(new(start, text.Length, new StyleMark(value.Style)));
                    break;
                case RubySpan ruby:
                    text.Append(ruby.Base);
                    marks.Add(new(start, text.Length, new RubyMark(ruby.Rt, ruby.Italic)));
                    break;
                case CommentSpan comment: marks.Add(new(start, start, new CommentMark(comment.Id, comment.Text))); break;
                case BreakSpan: text.Append('\n'); break;
            }
        }
        return new(text.ToString(), marks);
    }
}

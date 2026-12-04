namespace Everleaf.Core.Domain;

internal static class RichTextEdit
{
    internal static EditContent Slice(ChapterParagraph paragraph, int start, int end, bool includeLeadingAnchor)
    {
        var marks = new List<MarkRange>();
        foreach (var range in paragraph.Marks)
        {
            if (range.Mark is CommentMark)
            {
                if ((range.Start > start || includeLeadingAnchor && range.Start == start) && range.Start <= end)
                    marks.Add(range with { Start = range.Start - start, End = range.Start - start });
                continue;
            }
            var left = Math.Max(start, range.Start);
            var right = Math.Min(end, range.End);
            if (left < right) marks.Add(range with { Start = left - start, End = right - start });
        }
        return new EditContent(paragraph.Text[start..end], marks);
    }

    internal static EditContent Join(EditContent left, string inserted, StyleMark? inherited, EditContent right)
    {
        var marks = left.Marks.ToList();
        if (inherited is not null && inserted.Length > 0)
            marks.Add(new(left.Text.Length, left.Text.Length + inserted.Length, inherited));
        var offset = left.Text.Length + inserted.Length;
        marks.AddRange(right.Marks.Select(range => range with { Start = range.Start + offset, End = range.End + offset }));
        return new EditContent(left.Text + inserted + right.Text, marks);
    }

    internal static StyleMark? StyleAt(ChapterParagraph paragraph, int offset)
    {
        if (offset == paragraph.Text.Length) offset--;
        if (offset < 0 || paragraph.Text[offset] == '\n') return null;
        return paragraph.Marks.FirstOrDefault(range => range.Start <= offset && offset < range.End)?.Mark as StyleMark;
    }

    internal static void ProtectRuby(ChapterParagraph paragraph, int start, int end)
    {
        // TBD-11 暂不改变注音基字。允许在两端输入，拒绝进入或删改注音单元。
        if (paragraph.Marks.Any(range => range.Mark is RubyMark && (start == end
                ? range.Start < start && start < range.End
                : range.Start < end && start < range.End)))
            throw new InvalidOperationException("注音基字暂时只读。请在注音两侧编辑。");
    }

    internal static ChapterParagraph SetStyle(ChapterParagraph paragraph, int start, int end, TextStyle style, bool remove)
    {
        var marks = new List<MarkRange>();
        foreach (var range in paragraph.Marks)
        {
            if (range.Mark is not StyleMark || range.Start >= end || range.End <= start) marks.Add(range);
            else
            {
                if (range.Start < start) marks.Add(range with { End = start });
                if (range.End > end) marks.Add(range with { Start = end });
            }
        }
        if (!remove) marks.Add(new(start, end, new StyleMark(style)));
        return paragraph.WithContent(new(paragraph.Text, marks));
    }
}

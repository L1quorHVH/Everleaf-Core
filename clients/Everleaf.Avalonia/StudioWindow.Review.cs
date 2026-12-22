using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed record BeatLink(bool Done, string? Paragraph);
internal sealed record ReviewStyle(int Color, string Category, bool Resolved)
{
    public static string ColorFor(Preferences prefs, string id) => prefs.Notes.GetValueOrDefault(id) switch
    {
        { Resolved: true } => "#818C89",
        { Color: 1 } => "#238375", { Color: 2 } => "#BD5366", { Color: 3 } => "#5B75B9", _ => "#B27A23"
    };
}

internal sealed partial class StudioWindow
{
    private string BeatKey(int index) => Current.ChapterId + "-" +
        QuoteHint.Hash(Current.Metadata.Beats[index]) + "-" + Current.Metadata.Beats.Take(index).Count(x => x == Current.Metadata.Beats[index]);

    private BeatLink BeatAt(int index) => prefs.BeatLinks.GetValueOrDefault(BeatKey(index)) ?? new(false, null);

    private void BeatActions(int index) => Run(async () =>
    {
        var key = BeatKey(index);
        var link = BeatAt(index);
        var d = Dialog("情节点进度", 448, 355);
        var done = new CheckBox { Content = T("已完成"), IsChecked = link.Done };
        var para = Current.Content.Paragraphs;
        int start = 0;
        string? current = null;
        foreach (var p in para)
        {
            if (editor.CaretIndex <= start + p.Text.Length) { current = p.Id; break; }
            start += p.Text.Length + 1;
        }
        var bind = new CheckBox { Content = T("关联光标所在段落"), IsEnabled = current != null };
        var jump = B(T("定位到关联段落", 14, accent), () => d.Close(2), "定位到关联段落");
        jump.IsEnabled = link.Paragraph != null;
        d.Content = Box(Rows("Auto,*,Auto", T("情节点进度", 21, ink, true),
            Scroll(Stack(8, Wrap(Current.Metadata.Beats[index]), done, bind, jump)),
            Actions(d, "保存进度", () => d.Close(1))), paper, new(24));
        switch (await d.ShowDialog<int>(this))
        {
            case 1:
                prefs.BeatLinks[key] = new(done.IsChecked == true, bind.IsChecked == true ? current : link.Paragraph);
                Details(); prefs.Save(prefPath);
                break;
            case 2:
                int offset = 0;
                foreach (var p in para)
                {
                    if (p.Id == link.Paragraph) { Locate(offset, offset + p.Text.Length); return; }
                    offset += p.Text.Length + 1;
                }
                Notice("关联段落已移除或移到其他章节，请重新关联。");
                break;
        }
    });

    private void CopyHint(string from, string to)
    {
        if (prefs.Quotes.TryGetValue(from, out var hint)) prefs.Quotes[to] = hint;
        if (prefs.Notes.TryGetValue(from, out var style)) prefs.Notes[to] = style;
    }

    private string NoteLabel(string id, string text)
    {
        if (!prefs.Notes.TryGetValue(id, out var style)) return text;
        return (style.Resolved ? "✓ 已解决  " : "") + (style.Category.Length == 0 ? "" : $"[{style.Category}]  ") + text;
    }

    private void ManageNote(string id) => Run(async () =>
    {
        var note = Comments().Single(n => n.Id == id);
        int a = editor.SelectionStart, b = editor.SelectionEnd;
        var style = prefs.Notes.GetValueOrDefault(id) ?? new(0, "", false);
        var d = Dialog("编辑批注", 510, 500);
        var text = new TextBox { Text = note.Text, AcceptsReturn = true, Height = 130, TextWrapping = TextWrapping.Wrap };
        var color = Options(["琥珀", "松绿", "玫红", "靛蓝"], style.Color);
        var tag = new TextBox { Text = style.Category, PlaceholderText = "分类，例如伏笔", MaxLength = 32 };
        var resolved = new CheckBox { Content = T("已解决"), IsChecked = style.Resolved };
        var link = new CheckBox { Content = T("重新关联到正文选区"), IsEnabled = a != b };
        var quote = Wrap(note.Quote, 14, muted, 22);
        quote.MaxLines = 2;
        d.Content = Box(Rows("Auto,*,Auto", T("编辑批注", 22, ink, true), Scroll(Box(Stack(12, quote, text, Row("*,135", tag, color),
            resolved, link), pad: new(0, 15))), Actions(d, "保存批注", () => { if (!string.IsNullOrWhiteSpace(text.Text)) d.Close(true); })), paper, new(24));
        if (!await d.ShowDialog<bool>(this)) return;
        if (text.Text != note.Text || link.IsChecked == true)
            Command(new EditComment(a, b, id, text.Text!, link.IsChecked == true));
        if (link.IsChecked == true)
        {
            var range = Current.View.Text[Math.Min(a, b)..Math.Max(a, b)];
            prefs.Quotes[id] = new(range.Length, QuoteHint.Hash(range));
        }
        prefs.Notes[id] = new(color.SelectedIndex, tag.Text?.Trim() ?? "", resolved.IsChecked == true);
        Details(); marks.InvalidateVisual(); prefs.Save(prefPath);
    });

    private void BookReview() => Run(async () =>
    {
        var data = Ok(await core.ReadBookBlocksAsync(book.Id)).ToLookup(b => b.ParentId);
        var outline = Ok(await core.ReadOutlineAsync(book.Id));
        var entries = await Task.Run(() => ReadingOrder(outline).Select(chapter =>
            (Chapter: chapter, Notes: data[chapter.Id].OrderBy(b => b.Order, StringComparer.Ordinal)
                .SelectMany(p => BlockBody.Parse(p.Body.Json).Spans.OfType<CommentSpan>()).ToArray())).ToArray());
        var d = Dialog("全书批注与大纲", 680, 660);
        var filter = Options(["全部批注", "未解决", "已解决", "全书大纲"]);
        filter.Margin = new(8, 0, 0, 0);
        var query = new TextBox { PlaceholderText = "搜索章节、批注、分类或情节点" };
        var list = Stack(10);
        void Refresh()
        {
            list.Children.Clear();
            foreach (var (c, notes) in entries)
            {
                void Add(string label, string? id)
                {
                    if (!(c.Title + " " + label).Contains(query.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)) return;
                    var row = Stack(5, T(c.Title, 13, accent, true), Wrap(label, 15, ink, 24));
                    list.Children.Add(Box(B(row, () => d.Close((c.Id, id)), "打开原文", true), rail, new(10), 8));
                }
                if (filter.SelectedIndex == 3)
                {
                    Add(string.Join("\n", c.Beats.Select((beat, i) => $"{i + 1}. {beat}").Prepend(c.Summary ?? "暂无摘要")), null);
                    continue;
                }
                foreach (var note in notes)
                    {
                        var done = prefs.Notes.GetValueOrDefault(note.Id)?.Resolved == true;
                        if (filter.SelectedIndex == 1 && done || filter.SelectedIndex == 2 && !done) continue;
                        Add(NoteLabel(note.Id, note.Text), note.Id);
                    }
            }
            if (list.Children.Count == 0) list.Children.Add(T("没有符合条件的条目", 14, muted));
        }
        query.TextChanged += (_, _) => Refresh(); filter.SelectionChanged += (_, _) => Refresh(); Refresh();
        d.Content = Box(Rows("Auto,*", Stack(16, T("全书批注与大纲", 23, ink, true), Row("*,145", query, filter)),
            Scroll(Box(list, pad: new(0, 16)))), paper, new(24));
        var selected = await d.ShowDialog<(string? Chapter, string? Note)>(this);
        if (selected.Chapter == null) return;
        await OpenBook(book.Id, selected.Chapter);
        Panel(selected.Note == null ? 0 : 1);
        if (selected.Note != null) LocateComment(selected.Note);
    });
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

// Everleaf stores point comments. Only show the original range when its digest still matches.
internal sealed record QuoteHint(int Length, string Digest)
{
    public static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    public static int Start(Preferences prefs, ChapterParagraph paragraph, MarkRange range)
    {
        if (range.Mark is CommentMark comment && prefs.Quotes.TryGetValue(comment.Id, out var hint)
            && hint.Length > 0 && hint.Length <= range.End && Hash(paragraph.Text[(range.End - hint.Length)..range.End]) == hint.Digest)
            return range.End - hint.Length;
        return range.Start;
    }
}

internal sealed partial class StudioWindow
{
    private void SetText(EditorSnapshot s, int start, int end)
    {
        suppress = true;
        try
        {
            if (editor.Text != s.Content.Text) editor.Text = s.Content.Text;
            editor.SelectionStart = start; editor.SelectionEnd = end;
            marks.InvalidateVisual();
        }
        finally { suppress = false; }
    }
    // TextChanging runs synchronously, before a navigation can replace the chapter.
    // Only the changed UTF-16 range is sent to the core so surrounding marks survive.
    private void TextChanging(object? sender, TextChangingEventArgs e)
    {
        if (suppress || core?.Snapshot.Editor is not { } old) return;
        var value = (editor.Text ?? "").ReplaceLineEndings("\n");
        var before = old.Content.Text;
        if (value == before) return;
        int from = 0;
        while (from < before.Length && from < value.Length && before[from] == value[from]) from++;
        if (from > 0 && char.IsHighSurrogate(before[from - 1])) from--;
        int to = before.Length, stop = value.Length;
        while (to > from && stop > from && before[to - 1] == value[stop - 1]) { to--; stop--; }
        if (to < before.Length && char.IsLowSurrogate(before[to])) { to++; stop++; }
        var insert = value[from..stop];
        bool split = insert == "\n" && !softBreak;
        var result = core.Edit(old.Token, new ReplaceText(from, to, split ? "" : insert, split));
        if (result.Error != null)
        {
            SetText(old, from, to);
            Notice(result.Error.Diagnostic);
        }
        else if (editor.Text != Current.Content.Text) SetText(Current, Current.View.Anchor, Current.View.Caret);
        Changed();
    }
    private bool softBreak;
    private void Annotate(int a, int b, string value)
    {
        var before = Current;
        if (before.Content.Paragraphs.Count == 0) throw new InvalidOperationException("先写一段正文再添加批注。");
        var quote = before.Content.Text[Math.Min(a, b)..Math.Max(a, b)];
        if (quote.Contains('\n')) throw new InvalidOperationException("请选择同一段内的文字。");
        var old = before.Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().Select(c => c.Id).ToHashSet();
        var s = Ok(core.Edit(before.Token, new AddComment(a, b, value))).Editor!;
        var added = s.Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().First(c => !old.Contains(c.Id));
        if (quote.Length > 0) prefs.Quotes[added.Id] = new(quote.Length, QuoteHint.Hash(quote));
        DismissDeletion();
    }
    private void Changed()
    {
        DismissDeletion();
        Metrics(); marks.InvalidateVisual();
        if (tab == 1 || visibleCommentCount != Current.Content.Paragraphs.Sum(p => p.Marks.Count(m => m.Mark is CommentMark))) Details();
    }
    private void Command(EditorCommand command)
    {
        var view = Ok(core.Edit(Current.Token, command)).Editor!;
        SetText(view, view.View.Anchor, view.View.Caret);
        Changed();
    }
    private IEnumerable<(int Start, int End, string Quote, string Text, string Id)> Comments()
    {
        int offset = 0;
        foreach (var p in Current.Content.Paragraphs)
        {
            foreach (var m in p.Marks)
                if (m.Mark is CommentMark note)
                {
                    var start = QuoteHint.Start(prefs, p, m);
                    yield return (offset + start, offset + m.End, start == m.End ? "段落批注" : p.Text[start..m.End], note.Text, note.Id);
                }
            offset += p.Text.Length + 1;
        }
    }
    private void Locate(int start, int end)
    {
        if (focus) ToggleFocus();
        Dismiss();
        editor.Focus();
        editor.SelectionStart = start; editor.SelectionEnd = end;
        Dispatcher.UIThread.Post(() =>
        {
            if (TextSurface is { } p) p.BringIntoView(p.TextLayout.HitTestTextPosition(start).Inflate(15));
        }, DispatcherPriority.Loaded);
    }
    private void UpdateSelectionAction()
    {
        if (selectionAction == null) return;
        int a = Math.Min(editor.SelectionStart, editor.SelectionEnd);
        int b = Math.Max(editor.SelectionStart, editor.SelectionEnd);
        selectionAction.IsVisible = !focus && a < b && editor.Text is { } text && b <= text.Length
            && text.AsSpan(a, b - a).IndexOf('\n') < 0 && core.Snapshot.Editor?.IsReadOnly == false;
    }
    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (Composing || busy || showingShelf || closing) return;
        softBreak = e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape) { if (focus) ToggleFocus(); else Dismiss(); e.Handled = true; return; }
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.K: Search(); break;
            case Key.F when shift: ToggleFocus(); break;
            case Key.M: AddNote(); break;
            case Key.S: Run(async () => { Ok(await core.FlushAsync()); if (undoDeletion == null) banner.IsVisible = false; }); break;
            case Key.Z when !shift && undoDeletion != null: UndoDeletion(); break;
            case Key.Y:
            case Key.Z:
                Run(() => { Command(e.Key == Key.Y || shift ? new RedoEdit() : new UndoEdit()); return Task.CompletedTask; }); break;
            default: return;
        }
        e.Handled = true;
    }
}

// Geometry always comes from the same TextPresenter that handles IME, selection and hit testing.
internal sealed class ManuscriptLayer : Control
{
    private TextBox? text;
    private Func<EditorSnapshot>? get;
    private Func<bool>? focusing;
    private IBrush? paper, highlight;
    private Preferences prefs = null!;
    public void Attach(TextBox box, Func<EditorSnapshot> snapshot, Func<bool> focus, IBrush bg, IBrush note, Preferences settings)
    {
        prefs = settings;
        // Place highlights behind glyphs. Only focus mode needs an overlay.
        ZIndex = focus() ? 1 : -1;
        text = box; get = snapshot; focusing = focus; paper = bg; highlight = note;
        InvalidateVisual();
    }
    public override void Render(DrawingContext dc)
    {
        if (text?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } p ||
            get?.Invoke() is not { } s || !string.IsNullOrEmpty(p.PreeditText) || text.Text != s.Content.Text) return;
        var origin = p.TranslatePoint(default, this) ?? default;
        var layout = p.TextLayout;
        int offset = 0;
        foreach (var para in s.Content.Paragraphs)
        {
            var end = offset + para.Text.Length;
            if (focusing!())
            {
                if (text.CaretIndex < offset || text.CaretIndex > end)
                {
                    using var fade = dc.PushOpacity(.37);
                    foreach (var rect in layout.HitTestTextRange(offset, para.Text.Length))
                        dc.DrawRectangle(paper, null, rect.Translate((Vector)origin));
                }
            }
            else foreach (var m in para.Marks.Where(m => m.Mark is CommentMark))
            {
                int start = QuoteHint.Start(prefs, para, m);
                var endPoint = layout.HitTestTextPosition(offset).Translate((Vector)origin);
                var linePen = new Pen(new SolidColorBrush(Color.Parse("#B27A23")), 1.3);
                var x = Bounds.Width + 18; var y = endPoint.Center.Y - 5;
                dc.DrawRectangle(null, linePen, new Rect(x, y, 13, 10), 2, 2);
                dc.DrawLine(linePen, new Point(x + 2, y + 10), new Point(x + 2, y + 13));
                dc.DrawLine(linePen, new Point(x + 3, y + 4), new Point(x + 10, y + 4));
                if (start == m.End) continue;
                foreach (var region in layout.HitTestTextRange(offset + start, m.End - start))
                {
                    var r = region.Translate((Vector)origin);
                    var mark = new Rect(r.Left, r.Center.Y - text.FontSize * .57, r.Width, text.FontSize * 1.14);
                    dc.DrawRectangle(highlight, null, mark);
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#C29038")), 1), mark.BottomLeft, mark.BottomRight);
                }
            }
            offset = end + 1;
        }
    }
}

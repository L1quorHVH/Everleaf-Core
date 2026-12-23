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
    public static int Start(Preferences prefs, string text, int offset, MarkRange range)
    {
        if (range.Mark is CommentMark comment && prefs.Quotes.TryGetValue(comment.Id, out var hint)
            && hint.Length > 0 && hint.Length <= offset + range.End && Hash(text[(offset + range.End - hint.Length)..(offset + range.End)]) == hint.Digest)
            return offset + range.End - hint.Length;
        return offset + range.Start;
    }
}

internal sealed partial class StudioWindow
{
    private void SetText(EditorSnapshot s, int start, int end)
    {
        suppress = true;
        try
        {
            if (editor.Text != s.View.Text) editor.Text = s.View.Text;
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
        var before = old.View.Text;
        if (value == before) return;
        // Prefer the actual selection for repeated characters. A prefix diff alone can move an
        // insertion to the other side of a comment anchor when both sides contain the same text.
        if (editor.Commit is { } typed && typed.To <= before.Length &&
            value.Length == before.Length + typed.Text.Length - (typed.To - typed.From) &&
            value.AsSpan(typed.From, typed.Text.Length).SequenceEqual(typed.Text) &&
            value.AsSpan(0, typed.From).SequenceEqual(before.AsSpan(0, typed.From)) &&
            value.AsSpan(typed.From + typed.Text.Length).SequenceEqual(before.AsSpan(typed.To)))
        {
            ApplyInput(old, typed.From, typed.To, typed.Text, true);
            return;
        }
        int from = 0;
        while (from < before.Length && from < value.Length && before[from] == value[from]) from++;
        if (from > 0 && char.IsHighSurrogate(before[from - 1])) from--;
        int to = before.Length, stop = value.Length;
        while (to > from && stop > from && before[to - 1] == value[stop - 1]) { to--; stop--; }
        if (to < before.Length && char.IsLowSurrogate(before[to])) { to++; stop++; }
        ApplyInput(old, from, to, value[from..stop], false);
    }

    private Guid typingGroup;
    private long lastTyped;
    private int groupLength;
    private void ApplyInput(EditorSnapshot old, int from, int to, string insert, bool typed)
    {
        EditorCommand command;
        if (typed && from == to && insert.Length is > 0 and <= 32 && insert.IndexOfAny(['\n', '\r']) < 0)
        {
            var now = Environment.TickCount64;
            if (typingGroup == default || now - lastTyped > 1000 || groupLength + insert.Length > 32)
            {
                typingGroup = Guid.NewGuid();
                groupLength = 0;
            }
            command = new TypeText(from, insert, typingGroup);
            groupLength += insert.Length;
            lastTyped = now;
            if ("。！？!?；;".Contains(insert[^1])) typingGroup = default;
        }
        else
        {
            typingGroup = default;
            bool split = insert == "\n" && !softBreak;
            command = new ReplaceText(from, to, split ? "" : insert, split);
        }
        var result = core.Edit(old.Token, command);
        if (result.Error != null)
        {
            typingGroup = default;
            SetText(old, from, to);
            Notice(result.Error.Diagnostic);
        }
        else if (result.Value!.Editor is { } updated && editor.Text != updated.View.Text)
            SetText(updated, updated.View.Anchor, updated.View.Caret);
        Changed();
    }
    private bool softBreak;
    private void Annotate(int a, int b, string value)
    {
        var before = Current;
        if (before.Content.Paragraphs.Count == 0) throw new InvalidOperationException("先写一段正文再添加批注。");
        var quote = before.View.Text[Math.Min(a, b)..Math.Max(a, b)];

        var old = before.Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().Select(c => c.Id).ToHashSet();
        var s = Ok(core.Edit(before.Token, new AddComment(a, b, value))).Editor!;
        var added = s.Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().First(c => !old.Contains(c.Id));
        pendingBackup = true;
        if (quote.Length > 0) prefs.Quotes[added.Id] = new(quote.Length, QuoteHint.Hash(quote));
        DismissDeletion();
    }
    private void Changed()
    {
        DismissDeletion();
        pendingBackup = true;
        Metrics(); marks.InvalidateVisual();
        if (tab == 1)
        {
            if (!CommentCards().SequenceEqual(commentCards)) Details();
            return;
        }
        int count = 0;
        foreach (var paragraph in Current.Content.Paragraphs)
            foreach (var mark in paragraph.Marks)
                if (mark.Mark is CommentMark) count++;
        if (commentCards.Length != count) Details();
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
                    var start = QuoteHint.Start(prefs, Current.View.Text, offset, m);
                    yield return (start, offset + m.End, start == offset + m.End ? "段落批注" : Current.View.Text[start..(offset + m.End)], note.Text, note.Id);
                }
            offset += p.Text.Length + 1;
        }
    }
    // Positions can move on every keystroke without changing the card's contents.
    private IEnumerable<(string Id, string Quote, string Text)> CommentCards() =>
        Comments().Select(c => (c.Id, c.Quote, c.Text));

    private void LocateComment(string id)
    {
        foreach (var c in Comments())
            if (c.Id == id) { Locate(c.Start, c.End); return; }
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
        if (selectionAction == null || showingShelf || core?.Snapshot.Editor == null) return;
        UpdateWordLabel(Words());
        int a = Math.Min(editor.SelectionStart, editor.SelectionEnd);
        int b = Math.Max(editor.SelectionStart, editor.SelectionEnd);
        selectionAction.IsVisible = !focus && a < b && editor.Text is { } text && b <= text.Length
            && core.Snapshot.Editor?.IsReadOnly == false;
    }
    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
            or Key.Back or Key.Delete or Key.Enter or Key.Escape || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            typingGroup = default;
        if (Composing || busy || closing) return;
        if (creativePage != null)
        {
            if (e.Key == Key.Escape) { BackFromCreative(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            Settings();
            return;
        }
        if (showingShelf) return;
        softBreak = e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.Escape) { if (focus) ToggleFocus(); else Dismiss(); e.Handled = true; return; }
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.X or Key.C or Key.V when editor.IsFocused && !shift:
                TransferText(e.Key); break;
            case Key.K: Search(); break;
            case Key.F when shift: ToggleFocus(); break;
            case Key.M: AddNote(); break;
            case Key.S: Run(async () => { Ok(await core.FlushAsync()); lastSaved = DateTime.Now; if (undoDeletion == null) banner.IsVisible = false; }); break;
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
            get?.Invoke() is not { } s || !string.IsNullOrEmpty(p.PreeditText) || text.Text != s.View.Text) return;
        var origin = p.TranslatePoint(default, this) ?? default;
        var layout = p.TextLayout;
        int offset = 0;
        bool focus = focusing!();
        foreach (var para in s.Content.Paragraphs)
        {
            var end = offset + para.Text.Length;
            if (focus)
            {
                if (text.CaretIndex <= end)
                {
                    // A hard paragraph occupies whole lines, including its wrapped and soft-break lines.
                    var top = Math.Clamp(origin.Y + layout.HitTestTextPosition(offset).Top, 0, Bounds.Height);
                    var bottom = Math.Clamp(origin.Y + layout.HitTestTextPosition(end).Bottom, top, Bounds.Height);
                    using var fade = dc.PushOpacity(.37);
                    if (top > 0) dc.DrawRectangle(paper, null, new Rect(0, 0, Bounds.Width, top));
                    if (bottom < Bounds.Height) dc.DrawRectangle(paper, null, new Rect(0, bottom, Bounds.Width, Bounds.Height - bottom));
                    return;
                }
                offset = end + 1;
                continue;
            }
            foreach (var m in para.Marks)
            {
                if (m.Mark is not CommentMark note) continue;
                int start = QuoteHint.Start(prefs, s.View.Text, offset, m);
                var color = Color.Parse(ReviewStyle.ColorFor(prefs, note.Id));
                var endPoint = layout.HitTestTextPosition(offset).Translate((Vector)origin);
                var linePen = new Pen(new SolidColorBrush(color), 1.3);
                var x = Bounds.Width + 18; var y = endPoint.Center.Y - 5;
                dc.DrawRectangle(null, linePen, new Rect(x, y, 13, 10), 2, 2);
                dc.DrawLine(linePen, new Point(x + 2, y + 10), new Point(x + 2, y + 13));
                dc.DrawLine(linePen, new Point(x + 3, y + 4), new Point(x + 10, y + 4));
                if (start == offset + m.End) continue;
                foreach (var region in layout.HitTestTextRange(start, offset + m.End - start))
                {
                    var r = region.Translate((Vector)origin);
                    var mark = new Rect(r.Left, r.Center.Y - text.FontSize * .57, r.Width, text.FontSize * 1.14);
                    dc.DrawRectangle(new SolidColorBrush(color, .14), null, mark);
                    dc.DrawLine(new Pen(new SolidColorBrush(color), 1), mark.BottomLeft, mark.BottomRight);
                }
            }
            offset = end + 1;
        }
    }
}

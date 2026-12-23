using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed class ManuscriptPresenter : TextPresenter
{
    protected override Type StyleKeyOverride => typeof(TextPresenter);
    internal Action<TimeSpan>? LayoutMeasured { get; set; }
    protected override TextLayout CreateTextLayout()
    {
        if (LayoutMeasured is not { } measure) return base.CreateTextLayout();
        var start = Stopwatch.GetTimestamp();
        var layout = base.CreateTextLayout();
        measure(Stopwatch.GetElapsedTime(start));
        return layout;
    }
}

// Only committed text events may join an undo group. Paste, preedit and programmatic edits stay separate.
internal sealed class ManuscriptBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    internal (int From, int To, string Text)? Commit { get; private set; }

    private TextPresenter? presenter;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        presenter = e.NameScope.Find<TextPresenter>("PART_TextPresenter");
        SyncSelection();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Commit == null && (change.Property == SelectionStartProperty || change.Property == SelectionEndProperty))
            SyncSelection();
    }

    // During a committed input TextBox moves each endpoint separately. Exposing both
    // transient ranges makes the selection handles reformat the chapter twice.
    private void SyncSelection()
    {
        if (presenter == null) return;
        presenter.SelectionStart = SelectionStart;
        presenter.SelectionEnd = SelectionEnd;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (e.Text is { Length: > 0 } value)
            Commit = (Math.Min(SelectionStart, SelectionEnd), Math.Max(SelectionStart, SelectionEnd), value);
        try { base.OnTextInput(e); }
        finally { Commit = null; SyncSelection(); }
    }
}

internal sealed partial class StudioWindow
{
    private void UpdateWordLabel(int total)
    {
        var start = Math.Min(editor.SelectionStart, editor.SelectionEnd);
        var end = Math.Max(editor.SelectionStart, editor.SelectionEnd);
        wordLabel.Text = start < end && editor.Text is { } text && end <= text.Length
            ? $"选中 {WordCounter.Count(text.AsSpan(start, end - start)).Words:N0} 字"
            : $"本章 {total:N0} 字";
    }

    private void AttachWritingActions()
    {
        editor.LostFocus += (_, _) => typingGroup = default;
        var menu = new ContextMenu { FontFamily = ui, MinWidth = 190 };
        TextBlock.SetLineHeight(menu, 19);
        editor.ContextMenu = menu;
        menu.Opening += (_, args) =>
        {
            if (busy || closing || showingShelf || Composing) { args.Cancel = true; return; }
            var token = Current.Token;
            var selected = editor.SelectionStart != editor.SelectionEnd;
            bool writable = !Current.IsReadOnly;
            menu.Items.Clear();
            void Add(string label, Key key, Action action, bool enabled)
            {
                var item = new MenuItem
                {
                    Header = label, IsEnabled = enabled,
                    InputGesture = new KeyGesture(key, KeyModifiers.Control)
                };
                item.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (busy || closing || showingShelf || Composing || Current.Token != token) return;
                    editor.Focus();
                    action();
                });
                menu.Items.Add(item);
            }
            Add("剪切", Key.X, () => TransferText(Key.X), selected && writable);
            Add("复制", Key.C, () => TransferText(Key.C), selected);
            Add("粘贴", Key.V, () => TransferText(Key.V), writable);
            Add("全选", Key.A, editor.SelectAll, editor.Text?.Length > 0);
            menu.Items.Add(new Avalonia.Controls.Separator());
            Add("添加批注", Key.M, AddNote, writable && editor.Text?.Length > 0);
            if (selected && !focus && writable) CreativeSelection(menu, token);
            AddParagraphRemoval(menu, writable && !selected && Current.Content.Paragraphs.Count > 0);
        };
        AttachSelectionScroll();
    }

    private async void TransferText(Key key)
    {
        if (Clipboard == null || Composing || busy || closing || showingShelf) return;
        if (key != Key.C && editor.IsReadOnly) return;
        var token = Current.Token;
        var a = editor.SelectionStart;
        var b = editor.SelectionEnd;
        try
        {
            string? value = "";
            if (key == Key.V) value = await Clipboard.TryGetTextAsync();
            else
            {
                if (a == b) return;
                await Clipboard.SetTextAsync(editor.SelectedText);
                if (key == Key.C) return;
            }
            // The system clipboard may respond after a chapter switch or further typing.
            if (busy || closing || showingShelf || Composing || editor.IsReadOnly || Current.Token != token ||
                editor.SelectionStart != a || editor.SelectionEnd != b) return;
            if (key == Key.V && string.IsNullOrEmpty(value)) return;
            // Use the captured range directly, even when two adjacent phrases are identical.
            string insert = value!.ReplaceLineEndings("\n");
            Command(new ReplaceText(a, b, insert == "\n" ? "" : insert, insert == "\n"));
        }
        catch (Exception ex) { Notice("无法完成剪贴板操作。" + ex.Message); }
    }

    private void AttachSelectionScroll()
    {
        var scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        IPointer? drag = null;
        Point mouse = default;
        void Stop() { scroll.Stop(); drag = null; }
        editor.AddHandler(PointerPressedEvent, (_, e) =>
        {
            typingGroup = default;
            Stop();
            if (e.ClickCount == 1 && e.GetCurrentPoint(editor).Properties.IsLeftButtonPressed && !Composing)
                drag = e.Pointer;
        }, RoutingStrategies.Tunnel, true);
        editor.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (drag != e.Pointer) return;
            if (!e.GetCurrentPoint(editor).Properties.IsLeftButtonPressed) { Stop(); return; }
            mouse = e.GetPosition(reader);
            if (mouse.Y < 30 || mouse.Y > reader.Bounds.Height - 30) scroll.Start();
            else scroll.Stop();
        }, RoutingStrategies.Bubble, true);
        editor.AddHandler(PointerReleasedEvent, (_, _) => Stop(), RoutingStrategies.Tunnel, true);
        editor.PointerCaptureLost += (_, _) => Stop();
        Deactivated += (_, _) => Stop();
        Closed += (_, _) => Stop();
        scroll.Tick += (_, _) =>
        {
            if (drag?.Captured == null || busy || closing || showingShelf || Composing || TextSurface is not { } presenter)
            { Stop(); return; }
            double height = reader.Bounds.Height;
            double delta = mouse.Y < 30 ? mouse.Y - 30 : mouse.Y - (height - 30);
            var y = Math.Clamp(reader.Offset.Y + Math.Clamp(delta, -64, 64), 0, Math.Max(0, reader.Extent.Height - reader.Viewport.Height));
            if (y == reader.Offset.Y) { scroll.Stop(); return; }
            if (reader.TranslatePoint(new Point(mouse.X, Math.Clamp(mouse.Y, 0, height)), presenter) is not { } point) return;
            var hit = presenter.TextLayout.HitTestPoint(point + new Point(0, y - reader.Offset.Y));
            reader.Offset = new Vector(0, y);
            editor.SelectionEnd = hit.TextPosition;
        };
    }
}

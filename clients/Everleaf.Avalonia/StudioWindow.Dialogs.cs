using Avalonia;
using Avalonia.Platform.Storage;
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

internal sealed partial class StudioWindow
{
    private Window Dialog(string title, int width = 450, int height = 230)
    {
        var d = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            MinWidth = 340,
            MinHeight = 195,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = paper,
            Foreground = ink,
            FontFamily = ui,
            RequestedThemeVariant = RequestedThemeVariant,
            ShowInTaskbar = false
        };
        d.Resources["Hover"] = hover;
        TextOptions.SetTextRenderingMode(d, TextRenderingMode.Antialias);
        d.KeyDown += (_, e) => { if (e.Key == Key.Escape) d.Close(); };
        return d;
    }
    private async Task<string?> Ask(string title, string initial = "", bool multi = false, bool empty = false)
    {
        var d = Dialog(title, 460, multi ? 315 : 212);
        var field = new TextBox { Text = initial, AcceptsReturn = multi, TextWrapping = TextWrapping.Wrap, MaxLength = multi ? 10000 : 150 };
        var ok = Primary("确定", () => { var v = field.Text?.Trim() ?? ""; if (v.Length != 0 || empty) d.Close(v); });
        ok.IsDefault = !multi;
        var actions = Line(10, B(T("取消"), () => d.Close()), ok); actions.HorizontalAlignment = HorizontalAlignment.Right;
        d.Content = Box(Rows("Auto,*,Auto", T(title, 18, ink, true), Box(field, pad: new(0, 17)), actions), pad: new(24));
        d.Opened += (_, _) => { field.Focus(); field.SelectAll(); };
        return await d.ShowDialog<string?>(this);
    }
    private void NewBook() => Run(async () =>
    {
        if (await Ask("新建作品") is not { } name) return;
        var first = Ok(await core.CreateBookAsync(name)).Editor!;
        prefs.Covers[first.DocumentId] = 1 + shelf.Books.Length % 4;
        await OpenBook(first.DocumentId, first.ChapterId);
    });
    private void Update(ChapterMetadata meta)
    {
        Ok(core.UpdateMetadata(Current.Token, meta));
        pendingBackup = true;
        DismissDeletion();
        ChapterTitle(); Navigation(); Details();
    }
    private void EditSummary() => Run(async () =>
    {
        if (await Ask("本章摘要", Current.Metadata.Summary ?? "", true, true) is { } v) Update(Current.Metadata with { Summary = v.Length > 0 ? v : null });
    });
    private void EditBeat(int i) => Run(async () =>
    {
        var beats = Current.Metadata.Beats;
        if (await Ask(i < 0 ? "添加情节点" : "编辑情节点", i < 0 ? "" : beats[i], true) is not { } v) return;
        var links = Enumerable.Range(0, beats.Length).Select(BeatAt).ToList();
        if (i < 0) links.Add(new(false, null));
        SetBeats(i < 0 ? beats.Add(v) : beats.SetItem(i, v), links);
    });
    private void SetBeats(System.Collections.Immutable.ImmutableArray<string> beats, IReadOnlyList<BeatLink> links)
    {
        var keys = Enumerable.Range(0, Current.Metadata.Beats.Length).Select(BeatKey).ToArray();
        Update(Current.Metadata with { Beats = beats });
        foreach (var key in keys) prefs.BeatLinks.Remove(key);
        for (int i = 0; i < beats.Length; i++)
            if (links[i].Done || links[i].Paragraph != null) prefs.BeatLinks[BeatKey(i)] = links[i];
        Details();
    }
    private void DeleteBeat(int index) => Run(() =>
    {
        var original = Current.Metadata.Beats;
        var links = Enumerable.Range(0, original.Length).Select(BeatAt).ToArray();
        SetBeats(original.RemoveAt(index), links.Where((_, i) => i != index).ToArray());
        var token = Current.Token;
        Notice("已删除情节点", () =>
        {
            if (Current.Token == token) SetBeats(original, links);
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    });
    private void DeleteNote(string id) => Run(() =>
    {
        // Keep the quote hint so the core's undo can also restore the highlight.
        Command(new RemoveComment(editor.SelectionStart, editor.SelectionEnd, id));
        var token = Current.Token;
        Notice("已删除批注", () =>
        {
            if (Current.Token == token) Command(new UndoEdit());
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    });
    private void Goal() => Run(async () =>
    {
        if (await Ask("每日目标字数", prefs.Goal.ToString()) is not { } v) return;
        if (!int.TryParse(v, out var n) || n < 1 || n > 999999) throw new InvalidOperationException("目标字数应在 1 到 999999 之间。");
        prefs.Goal = n; Details();
    });
    private void AddNote() => Note(editor.SelectionStart, editor.SelectionEnd);
    private void Note(int a, int b) => Run(async () =>
    {
        if (await Ask("添加批注", "", true) is not { } v) return;
        Annotate(a, b, v); Panel(1);
    });
    private void Panel(int index)
    {
        focus = false; showRight = true; if (tier == 0) showLeft = false;
        tab = index; ResizeStudio(); Details(); marks.InvalidateVisual();
    }
    private void SelectTab(int i) => Run(async () =>
    {
        if (i == 2) versions = Ok(await core.ReadVersionsAsync(book.Id));
        Panel(i);
    });
    private void NewVersion() => Run(async () =>
    {
        if (await Ask("保存作品版本") is not { } name) return;
        Ok(await core.CreateNamedVersionAsync(book.Id, name));
        versions = Ok(await core.ReadVersionsAsync(book.Id)); Panel(2);
    });
    private void ReadVersion(ManuscriptVersion v) => Run(() => CompareChapter(v));
    private void Search() => Run(async () =>
    {
        var d = Dialog("搜索全书", 560, 500);
        var input = new TextBox { PlaceholderText = "章节名、摘要或正文" };
        var results = Stack(5);
        var find = Primary("搜索", () => { });
        find.IsDefault = true;
        var requested = 0;
        async Task Find()
        {
            int ticket = ++requested;
            var q = input.Text?.Trim() ?? "";
            results.Children.Clear();
            if (q.Length == 0) return;
            try
            {
                await Task.Delay(150);
                if (ticket != requested) return;
                var matches = Ok(await core.SearchAsync(book.Id, q));
                if (ticket != requested) return;
                var labels = chapters.ToDictionary(c => c.Id, EntryTitle);
                foreach (var (id, label) in labels.Where(c => c.Value.Contains(q, StringComparison.OrdinalIgnoreCase)))
                    results.Children.Add(B(T(label, 15, accent), () => d.Close((id, (SearchHit?)null)), stretch: true));
                foreach (var hit in matches.Body.Concat(matches.Summary).Where(h => h.ChapterId != null))
                    results.Children.Add(B(Stack(4, T(labels.GetValueOrDefault(hit.ChapterId!, hit.Location), 13, accent), Wrap(hit.Snippet)), () => d.Close((hit.ChapterId!, hit)), stretch: true));
                if (results.Children.Count == 0) results.Children.Add(T("没有找到匹配内容", 14, muted));
            }
            catch (Exception ex) { if (ticket == requested) results.Children.Add(Wrap(ex.Message)); }
        }
        input.TextChanged += async (_, _) => await Find();
        find.Click += async (_, _) => await Find();
        d.Closed += (_, _) => requested++;
        d.Content = Box(Rows("Auto,*", Row("*,Auto", input, Box(find, pad: new(10, 0, 0, 0))), Scroll(Box(results, pad: new(0, 16)))), pad: new(24));
        d.Opened += (_, _) => input.Focus();
        var result = await d.ShowDialog<(string Id, SearchHit? Hit)?>(this);
        if (result is not { } item) return;
        await OpenBook(book.Id, item.Id);
        if (item.Hit is not { } h) return;
        if (h.Field == SearchField.Summary) { Panel(0); return; }
        int at = 0;
        foreach (var p in Current.Content.Paragraphs)
        {
            if (p.Id == h.BlockId) { Locate(at + h.Offset, at + h.Offset + h.Length); break; }
            at += p.Text.Length + 1;
        }
    });
    private void Appearance()
    {
        var fly = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var themes = Line(6);
        foreach (var name in new[] { "暖纸", "清白", "夜航" })
        {
            var item = B(T(name, 14, ink), () => { fly.Hide(); prefs.Theme = name; Palette(); RenderWriter(); });
            if (name == prefs.Theme) item.Background = active;
            themes.Children.Add(item);
        }
        var font = new ComboBox { ItemsSource = new[] { "青笺宋体", "系统黑体" }, SelectedIndex = prefs.Sans ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        font.SelectionChanged += (_, _) => { prefs.Sans = font.SelectedIndex == 1; Typography(); };
        var spacing = new Slider { Minimum = 1.5, Maximum = 2.4, Value = prefs.Spacing, Width = 180 };
        spacing.ValueChanged += (_, _) => { prefs.Spacing = spacing.Value; Typography(); };
        fly.Content = Stack(10, T("外观", 13, muted), themes, font, Line(14, T("字号"), I("minus", "缩小", () => Zoom(-5)), I("plus", "放大", () => Zoom(5))), Line(8, T("行距"), spacing));
        fly.ShowAt(header);
    }
    private void More()
    {
        var fly = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        Button Item(string glyph, string text, Action action) => B(Line(10, Glyph(glyph), T(text)), () => { fly.Hide(); action(); }, stretch: true);
        fly.Content = Stack(3, Item("history", "保存作品版本", NewVersion),
            Item("note", "添加批注", AddNote), Item("book", "全书批注与大纲", BookReview),
            Item("export", "导出作品…", ExportBook), Item("export", "导出本章 TXT", Export));
        fly.ShowAt(header);
    }
    private void Export() => Run(async () =>
    {
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "导出本章",
            SuggestedFileName = Current.Metadata.Title + ".txt",
            DefaultExtension = "txt",
            FileTypeChoices = [FilePickerFileTypes.TextPlain]
        });
        if (file == null) return;
        var path = file.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
        await WriteExportFile(path, ".txt", async stream =>
        {
            await using var output = new StreamWriter(stream, leaveOpen: true);
            await output.WriteAsync(Current.Content.ExportText);
        });
        Notice("已导出本章。");
    });
}

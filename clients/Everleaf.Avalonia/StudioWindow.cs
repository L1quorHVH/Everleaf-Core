using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Everleaf.Application;
using Everleaf.Core.Domain;
using Everleaf.Hosting;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow : Window
{
    private Workspace core = null!;
    private EditorSnapshot Current => core.Snapshot.Editor!;
    private readonly string prefPath, folder;
    private readonly bool example;
    private readonly string? capture;
    private Preferences prefs = new();
    private LibraryShelf shelf = new([], [], false);
    private BookOutline book = null!;
    private OutlineEntry[] chapters = [];
    private readonly HashSet<string> folded = [];
    private readonly Grid surface = new(), shell = new();
    private readonly Border left = new(), right = new(), veil = new(), header = new(), footer = new(), banner = new(), heading = new();
    private readonly StackPanel article = new();
    private readonly ScrollViewer reader;
    private readonly ManuscriptBox editor = new()
    {
        Classes = { "manuscript" },
        AcceptsReturn = true,
        NewLine = "\n",
        IsUndoEnabled = false,
        ClearSelectionOnLostFocus = false,
        IsInactiveSelectionHighlightEnabled = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 160,
        VerticalAlignment = VerticalAlignment.Top
    };
    private readonly ManuscriptLayer marks = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool busy = true, closing, closed, showingShelf = true, focus, showLeft = true, showRight = true, suppress, saving;
    private int tier = -1, tab;
    private (string Id, string Quote, string Text)[] commentCards = [];
    private Image? navArt;
    private long today;
    private int baseCount;
    private TextBlock saved = new(), wordLabel = new(), timeLabel = new(), daily = new(), percent = new();
    private Border meter = new();
    private Button? selectionAction;
    private Func<Task>? undoDeletion;
    private Control? shelfPage;
    private string? displayedChapter;
    private ChapterContent? countedContent;
    private int countedWords;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChapterParagraph, ParagraphCount> counts = new();
    private sealed record ParagraphCount(int Words);
    private ImmutableArray<ManuscriptVersion> versions = [];
    private int zoom => (int)prefs.Zoom;
    private TextPresenter? TextSurface => editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
    private bool Composing => !string.IsNullOrEmpty(TextSurface?.PreeditText);

    public StudioWindow(string[] args, string? libraryDirectory = null)
    {
        capture = args.FirstOrDefault(s => s.StartsWith("--check="))?[8..];
        example = args.Contains("--demo") || capture != null;
        // A fresh XDG_DATA_HOME may not exist yet. Never treat the working directory as a library.
        folder = capture != null ? Path.Combine(Path.GetFullPath(capture), Guid.NewGuid().ToString("N")) :
            libraryDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), "Everleaf.Studio", example ? "Preview" : "Library");
        prefPath = Path.Combine(folder, "studio.json");
        if (Path.IsPathFullyQualified(folder)) prefs = Preferences.Load(prefPath);
        FontFamily = ui; FontSize = 14;
        Width = 1440; Height = 940; MinWidth = 560; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = example ? "Everleaf · 青笺  —  示例书架" : "Everleaf · 青笺";
        Palette();
        TextOptions.SetTextRenderingMode(surface, TextRenderingMode.Antialias);
        Content = surface;
        reader = Scroll(article);
        // Scroll the caret into view, not the entire chapter when the first click focuses the editor.
        reader.BringIntoViewOnFocusChange = false;
        surface.Children.Add(shell);
        shell.Children.Add(Rows("64,*,44", header, reader, footer));
        veil.Background = Brush("#28132922");
        veil.PointerPressed += (_, _) => Dismiss();
        shell.Children.Add(veil);
        shell.Children.Add(left); shell.Children.Add(right);
        left.HorizontalAlignment = HorizontalAlignment.Left;
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var manuscript = new Grid { Children = { editor, marks } };
        article.Children.Add(heading); article.Children.Add(manuscript);
        article.HorizontalAlignment = HorizontalAlignment.Stretch;
        surface.Children.Add(banner);
        banner.IsVisible = false; banner.VerticalAlignment = VerticalAlignment.Bottom;
        banner.HorizontalAlignment = HorizontalAlignment.Center; banner.Margin = new(18, 0, 18, 54); banner.MaxWidth = 680;
        banner.Padding = new(14, 8); banner.CornerRadius = new(9);
        shell.IsVisible = false;
        AttachWritingActions();
        editor.TextChanging += TextChanging;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty)
                UpdateSelectionAction();
            if (e.Property == TextBox.CaretIndexProperty || e.Property == TextBox.SelectionEndProperty) marks.InvalidateVisual();
        };
        editor.SizeChanged += (_, _) => marks.InvalidateVisual();

        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => ResizeStudio();
        Opened += async (_, _) => await Start();
        Closing += ClosingStudio;
        timer.Tick += async (_, _) => await Autosave();
    }

    private static T Ok<T>(WorkspaceResult<T> result) =>
        result.IsSuccess ? result.Value! : throw new InvalidOperationException(result.Error!.Diagnostic);
    private async Task Start()
    {
        try
        {
            if (!Path.IsPathFullyQualified(folder))
                throw new IOException("无法定位用户数据目录，请检查系统的用户目录设置。");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "data.db");
            bool fresh = !File.Exists(path);
            core = Ok(await EverleafRuntime.OpenAsync(new(path)));
            if (example && fresh) await SeedAsync();
            shelf = Ok(await core.ReadShelfAsync());
            if (prefs.LastBook is { } last && shelf.Books.Any(b => b.Id == last)) await OpenBook(last);
            else ShowShelf();
            timer.Start(); busy = false;
            if (capture != null) await CheckDesktop(capture);
        }
        catch (Exception ex)
        {
            busy = false;
            if (capture != null) { File.WriteAllText(Path.Combine(capture, "failure.txt"), ex.ToString()); Environment.Exit(1); }
            Notice("打开失败　" + ex.Message);
        }
    }
    private void DismissDeletion()
    {
        if (undoDeletion == null) return;
        undoDeletion = null;
        banner.IsVisible = false;
    }

    private void Notice(string message, Func<Task>? restore = null)
    {
        undoDeletion = restore;
        banner.Background = ink;
        var line = Line(14, Wrap(message, 14, paper, 23));
        if (restore != null)
        {
            var undo = B(T("撤销", 14, ink, true), UndoDeletion, "撤销删除");
            undo.Background = paper;
            line.Children.Add(undo);
        }
        var close = B(Glyph("close", paper, 16), () => { undoDeletion = null; banner.IsVisible = false; }, "关闭提示");
        line.Children.Add(close);
        banner.Child = line;
        banner.IsVisible = true;
    }

    private void UndoDeletion() => Run(() =>
    {
        var restore = undoDeletion;
        DismissDeletion();
        return restore?.Invoke() ?? Task.CompletedTask;
    });

    private async void Run(Func<Task> action)
    {
        if (busy || closing) return;
        if (Composing) { Notice("请先确认或取消当前输入法候选。"); return; }
        typingGroup = default;
        busy = true; editor.IsReadOnly = true;
        try { await action(); }
        catch (Exception ex) { Notice(ex.Message); }
        finally
        {
            busy = false;
            editor.IsReadOnly = core.Snapshot.Editor?.IsReadOnly != false;
            if (!showingShelf) Metrics();
        }
    }

    private async Task Autosave()
    {
        if (busy || saving || closing || core.Snapshot.Editor?.IsDirty != true) return;
        saving = true;
        try
        {
            var result = await core.SaveIfDueAsync();
            if (!result.IsSuccess) Notice("保存失败，稿件保留在窗口中。Ctrl+S 重试。" + result.Error!.Diagnostic);
            if (!showingShelf) Metrics();
        }
        finally { saving = false; }
    }
    private async void ClosingStudio(object? sender, WindowClosingEventArgs e)
    {
        if (closed) return;
        if (core == null) { e.Cancel = busy; return; }
        e.Cancel = true;
        if (busy || closing || Composing) { if (Composing) Notice("请先完成当前输入再关闭。"); return; }
        closing = true; editor.IsReadOnly = true;
        try
        {
            RememberPosition();
            prefs.Save(prefPath);
            Ok(await core.TryCloseAsync());
            timer.Stop(); closed = true;
            Dispatcher.UIThread.Post(Close);
        }
        catch (Exception ex) { closing = false; editor.IsReadOnly = Current?.IsReadOnly != false; Notice("关闭前保存失败，稿件已保留在窗口中。" + ex.Message); }
    }

    private void RememberPosition()
    {
        // Creating a chapter can change the core session before the editor paints the new text.
        if (!showingShelf && displayedChapter != null)
            prefs.Positions[displayedChapter] = new(editor.CaretIndex, reader.Offset.Y);
    }

    private static OutlineEntry[] ReadingOrder(BookOutline outline)
    {
        var grouped = outline.Entries.Where(e => e.Kind == BlockKind.Chapter).ToLookup(e => e.VolumeId);
        return grouped[null].Concat(outline.Entries.Where(e => e.Kind == BlockKind.Volume)
            .SelectMany(v => grouped[v.Id])).ToArray();
    }
    private async Task OpenBook(string doc, string? preferred = null)
    {
        RememberPosition();
        Ok(await core.FlushAsync());
        var next = Ok(await core.ReadOutlineAsync(doc));
        var entries = ReadingOrder(next);
        var target = entries.FirstOrDefault(c => c.Id == (preferred ?? prefs.Chapters.GetValueOrDefault(doc))) ?? entries.First();
        var stats = Ok(await core.ReadProgressAsync(doc, DateOnly.FromDateTime(DateTime.Today)));
        var opened = Ok(await core.OpenChapterAsync(doc, target.Id)).Editor!;
        bool changedBook = book?.Id != doc;
        book = next; chapters = entries;
        if (changedBook)
        {
            folded.Clear(); tab = 0;
            foreach (var v in book.Entries.Where(e => e.Kind == BlockKind.Volume)) folded.Add(v.Id);
        }
        if (target.VolumeId != null) folded.Remove(target.VolumeId);
        prefs.LastBook = doc; prefs.Chapters[doc] = target.Id;
        today = stats.TodayNet; baseCount = Words();
        showingShelf = false;
        if (shelfPage != null) { surface.Children.Remove(shelfPage); shelfPage = null; }
        DismissDeletion();
        shell.IsVisible = true; banner.IsVisible = false;
        displayedChapter = target.Id;
        var position = prefs.Positions.GetValueOrDefault(target.Id);
        var caret = Math.Clamp(position?.Caret ?? 0, 0, opened.View.Text.Length);
        if (caret > 0 && caret < opened.View.Text.Length && char.IsLowSurrogate(opened.View.Text[caret])) caret--;
        SetText(opened, caret, caret);
        editor.IsReadOnly = opened.IsReadOnly;
        if (tab == 2) tab = 0;
        Dismiss(); RenderWriter();
        reader.Offset = default;
        if (position is { ScrollY: > 0 })
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!showingShelf && displayedChapter == target.Id && editor.CaretIndex == caret)
                    reader.Offset = new(0, position.ScrollY);
            }, DispatcherPriority.Loaded);
        }
        prefs.Save(prefPath);
    }
    private async Task ToShelf()
    {
        RememberPosition();
        Ok(await core.FlushAsync());
        DismissDeletion();
        shelf = Ok(await core.ReadShelfAsync());
        ShowShelf();
    }
    private int Words()
    {
        var content = Current.Content;
        if (ReferenceEquals(countedContent, content)) return countedWords;
        int total = 0;
        foreach (var paragraph in content.Paragraphs)
            if (paragraph.Kind.CountsAsBody())
                total += counts.GetValue(paragraph, static p => new(WordCounter.Count(p.Text).Words)).Words;
        countedContent = content;
        return countedWords = total;
    }
    private void Metrics()
    {
        int n = Words();
        UpdateWordLabel(n);
        timeLabel.Text = $"约 {Math.Max(1, (n + 349) / 350)} 分钟";
        saved.Text = Current.IsReadOnly ? "只读" : Current.SaveState switch { SessionSaveState.Failed => "保存失败 · Ctrl+S 重试", SessionSaveState.Pending => "待保存", SessionSaveState.Saving => "正在保存…", _ => "已保存" };
        long total = Math.Max(0, today + n - baseCount);
        daily.Text = total.ToString("N0");
        double rate = total / (double)Math.Max(1, prefs.Goal);
        percent.Text = rate.ToString("0%");
        meter.Width = Math.Clamp(rate, 0, 1) * Math.Max(0, right.Width - 49);
    }
    private void ResizeStudio()
    {
        double width = ClientSize.Width, height = ClientSize.Height;
        if (width <= 0) return;
        int mode = width >= 1180 ? 2 : width >= 860 ? 1 : 0;
        bool change = mode != tier;
        if (change) { tier = mode; showLeft = mode >= 1; showRight = mode == 2; }
        left.Width = Math.Clamp(width * .196, 248, 304);
        right.Width = Math.Clamp(width * .215, 284, 344);
        left.IsVisible = showLeft && !focus; right.IsVisible = showRight && !focus;
        veil.IsVisible = !focus && (showLeft && mode == 0 || showRight && mode < 2);
        shell.Children[0].Margin = new(left.IsVisible && mode >= 1 ? left.Width : 0, 0, right.IsVisible && mode == 2 ? right.Width : 0, 0);
        article.Margin = new(width < 700 ? 32 : Math.Clamp(width * .05, 48, 96), Math.Clamp(height * .072, 42, 92), width < 700 ? 32 : Math.Clamp(width * .05, 48, 96), height * .16);
        if (!showingShelf && book != null && core.Snapshot.Editor != null)
        {
            Header(); ChapterTitle(); Footer(); Metrics();
            if (change) Navigation();
            if (navArt != null)
            {
                navArt.Height = Math.Clamp(height * .26, 108, left.Width);
                navArt.IsVisible = CoverIndex(book.Id) == 0 && height > 670;
            }
        }
    }
    private void Dismiss()
    {
        if (tier < 2) showRight = false;
        if (tier == 0) showLeft = false;
        ResizeStudio();
    }
    private void ToggleFocus()
    {
        focus = !focus; Dismiss(); RenderWriter(); editor.Focus();
    }
    private void RenderWriter()
    {
        ResizeStudio(); Navigation(); Header(); ChapterTitle(); Details(); Footer(); Typography(); Metrics();
    }
}

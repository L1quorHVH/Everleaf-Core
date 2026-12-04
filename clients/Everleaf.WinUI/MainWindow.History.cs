using Everleaf.Client;
using System.Collections.Immutable;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Everleaf.Editor;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Everleaf;

public sealed partial class MainWindow
{
    private sealed record ResultRow<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private bool CanUseManuscriptTools => !_lab && !_opening && !_navigating && !IsSettings && !IsShelf && _outline is not null;
    private bool CanRecordCloseout => !_lab && !IsShelf && _service?.IsReadOnly == false && _opened is not null;

    private Task<ManuscriptVersion?> RecordMilestoneAsync(Milestone milestone)
    {
        var service = _service;
        var chapter = _opened;
        return service is { IsReadOnly: false } && chapter is not null
            ? Task.Run(() => service.CreateMilestone(chapter.DocumentId, chapter.ChapterId, milestone))
            : Task.FromResult<ManuscriptVersion?>(null);
    }

    private async void Closeout_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async _ =>
    {
        var version = await RecordMilestoneAsync(Milestone.Closeout);
        SetNotice(version is null ? "今天的收工版本已保存。" : "已保存今天的收工版本。");
    });

    private async void MarkDone_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        if (_opened is not { } chapter) return;
        var revision = _autosave?.Revision ?? chapter.Revision;
        var version = await Task.Run(() => service.MarkChapterDone(chapter.DocumentId, chapter.ChapterId, revision));
        if (version is not null)
        {
            // 里程碑 seq 是作品级版点。重新读该章级修订号，避免把另一章的 seq 用于本章保存。
            await LoadWriterAsync(chapter.DocumentId, chapter.ChapterId);
            SetNotice("本章已标记为完成，并保存了版本。");
        }
        else SetNotice("本章已经标记为完成。");
    });

    private async void Search_Click(object sender, RoutedEventArgs e) => await ShowSearchAsync();
    private async void SearchShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (!CanUseManuscriptTools || Editor.IsComposing) return;
        e.Handled = true;
        await ShowSearchAsync();
    }

    private Task ShowSearchAsync() => NavigateAsync(async service =>
    {
        var doc = _outline!.Id;
        var chapter = _opened?.ChapterId;
        var input = new TextBox { Header = "检索词", MaxLength = 512 };
        var scope = new ComboBox { Header = "范围", ItemsSource = chapter is null ? new[] { "全书" } : new[] { "本章", "全书" }, SelectedIndex = 0 };
        var find = new Button { Content = "查找", IsEnabled = false };
        var list = new ListBox { Height = 270 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = ToolDialog("找稿", ToolStack(input, scope, find, status, list), "打开结果");
        dialog.IsPrimaryButtonEnabled = false;
        var generation = 0;
        var working = false;
        input.TextChanged += (_, _) =>
        {
            generation++;
            find.IsEnabled = !working && !string.IsNullOrWhiteSpace(input.Text);
            list.ItemsSource = null;
            status.Text = "";
        };
        scope.SelectionChanged += (_, _) => { generation++; list.ItemsSource = null; status.Text = ""; };
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is ResultRow<SearchHit>;
        dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        async Task RunQuery()
        {
            var query = input.Text.Trim();
            if (working || query.Length == 0) return;
            var token = generation;
            var selectedChapter = scope.SelectedItem as string == "本章" ? chapter : null;
            working = true;
            find.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => service.Search(doc, query, selectedChapter));
                if (token != generation) return;
                var rows = result.Body.Concat(result.Summary).Select(hit => new ResultRow<SearchHit>(
                    hit, $"[{(hit.Field == SearchField.Body ? "正文" : "摘要")}] {hit.Location} · {hit.Snippet}")).ToArray();
                list.ItemsSource = rows;
                list.SelectedIndex = rows.Length > 0 ? 0 : -1;
                status.Text = rows.Length == 0 ? "没有匹配的内容。" : $"正文 {result.Body.Length} 条，摘要 {result.Summary.Length} 条" +
                    (result.HasMore ? "。还有更多结果，可缩小范围。" : "。");
            }
            catch (Exception error) { if (token == generation) status.Text = error.Message; }
            finally { working = false; find.IsEnabled = !string.IsNullOrWhiteSpace(input.Text); }
        }
        find.Click += async (_, _) => await RunQuery();
        input.KeyDown += async (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; await RunQuery(); } };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedItem is not ResultRow<SearchHit> row) return;
        var hit = row.Value;
        if (hit.ChapterId is null)
        {
            await ToolDialog(hit.Field == SearchField.Summary ? $"卷摘要 · {hit.Location}" : "未归章正文",
                ToolStack(ReadOnlyText(hit.SourceText)), null).ShowAsync();
            return;
        }
        await LoadWriterAsync(doc, hit.ChapterId);
        if (_opened?.ChapterId != hit.ChapterId) { SetNotice("命中的章节已变化，请重新检索。"); return; }
        if (hit.Field == SearchField.Body)
        {
            if (!Editor.SelectSearchHit(hit.BlockId, hit.SourceText, hit.Offset, hit.Length)) SetNotice("命中段落已变化，请重新检索。");
            return;
        }
        var summary = SummaryInput.Text;
        if (summary.ReplaceLineEndings("\n") != hit.SourceText.ReplaceLineEndings("\n"))
        {
            SetNotice("命中摘要已变化，请重新检索。");
            return;
        }
        _focusMode = false;
        SetOutlineOpen(true);
        SummaryInput.IsEnabled = true;
        // TextBox 可能规范化换行。检索返回每个摘要的首次命中，按控件的文本定位。
        var match = hit.SourceText.Substring(hit.Offset, hit.Length);
        var offset = summary.IndexOf(match, StringComparison.OrdinalIgnoreCase);
        if (offset >= 0)
        {
            SummaryInput.Focus(FocusState.Programmatic);
            SummaryInput.Select(offset, hit.Length);
        }
    });

    private async void Versions_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        var doc = _outline!.Id;
        var list = new ListBox { Height = 300 };
        var more = new Button { Content = "加载更多" };
        var rows = new List<ResultRow<ManuscriptVersion>>();
        var offset = 0;
        var dialog = ToolDialog("版本历史", ToolStack(list, more), "打开只读稿");
        dialog.SecondaryButtonText = service.IsReadOnly ? "" : "保存版本";
        dialog.IsPrimaryButtonEnabled = false;
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is ResultRow<ManuscriptVersion>;
        async Task ReadPage()
        {
            more.IsEnabled = false;
            var page = await Task.Run(() => service.ReadVersions(doc, offset));
            offset += page.Length;
            foreach (var item in page)
            {
                if (rows.Any(row => row.Value.Id == item.Id)) continue;
                var badge = item.IsAutomatic ? "自动" : "命名";
                var date = DateTimeOffset.FromUnixTimeMilliseconds(item.CreatedAt).LocalDateTime;
                rows.Add(new(item, $"[{badge}] {item.Label} · {date:MM-dd HH:mm} · {item.Words:N0} 字"));
            }
            list.ItemsSource = rows.ToArray();
            list.SelectedIndex = rows.Count > 0 ? 0 : -1;
            more.IsEnabled = page.Length == 80;
        }
        await ReadPage();
        if (rows.Count == 0) ((StackPanel)dialog.Content).Children.Insert(0, new TextBlock { Text = "这部作品还没有版本。" });
        more.Click += async (_, _) =>
        {
            try { await ReadPage(); }
            catch (Exception error) { SetNotice(error.Message); }
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            var name = new TextBox { Header = "版本名称", MaxLength = 100 };
            var note = new TextBox { Header = "备注（可选）", TextWrapping = TextWrapping.Wrap, AcceptsReturn = true };
            var named = ToolDialog("保存命名版本", ToolStack(name, note), "保存");
            named.IsPrimaryButtonEnabled = false;
            name.TextChanged += (_, _) => named.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
            named.Opened += (_, _) => name.Focus(FocusState.Programmatic);
            if (await named.ShowAsync() == ContentDialogResult.Primary)
            {
                await Task.Run(() => service.CreateNamedVersion(doc, name.Text.Trim(), string.IsNullOrWhiteSpace(note.Text) ? null : note.Text));
                SetNotice("已保存命名版本。");
            }
        }
        else if (result == ContentDialogResult.Primary && list.SelectedItem is ResultRow<ManuscriptVersion> row)
        {
            var historical = await Task.Run(() => service.ReadVersionContent(doc, row.Value.Id));
            await ShowHistoricalAsync(service, historical);
        }
    });

    private async Task ShowHistoricalAsync(WorkspaceClient service, HistoricalManuscript historical)
    {
        var blocks = historical.Blocks;
        var volumes = blocks.Where(b => b.Kind == BlockKind.Volume).ToDictionary(b => b.Id);
        var chapters = blocks.Where(b => b.Kind == BlockKind.Chapter)
            .OrderBy(b => b.ParentId is { } p && volumes.TryGetValue(p, out var volume) ? volume.Order : b.Order, StringComparer.Ordinal)
            .ThenBy(b => b.Order, StringComparer.Ordinal)
            .Select(b => new ResultRow<BlockSnapshot?>(b,
                b.ParentId is { } p && volumes.TryGetValue(p, out var volume) ? $"{volume.Body.Plain} / {b.Body.Plain}" : b.Body.Plain)).ToList();
        var chapterIds = chapters.Select(item => item.Value!.Id).ToHashSet();
        var unfiled = blocks.Where(b => b.Kind.IsWritingBlock() && (b.ParentId is null || !chapterIds.Contains(b.ParentId))).ToArray();
        if (unfiled.Length > 0 || chapters.Count == 0) chapters.Add(new(null, "未归章"));
        var selector = new ComboBox { Header = "章", ItemsSource = chapters.ToArray() };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3 };
        var viewer = new EditorHost { Height = 350 };
        viewer.SetAppearance(_palette, _display.FontSize);
        void Display()
        {
            var chapter = (selector.SelectedItem as ResultRow<BlockSnapshot?>)?.Value;
            IEnumerable<BlockSnapshot> body = chapter is null ? unfiled : blocks.Where(b => b.ParentId == chapter.Id && b.Kind.IsWritingBlock());
            viewer.OpenChapter(new WorkspaceEditor(new ChapterContent(body.OrderBy(b => b.Order, StringComparer.Ordinal)
                .Select(ChapterParagraph.FromSnapshot).ToImmutableList())), writable: false);
            summary.Text = chapter?.Summary is { Length: > 0 } text ? "摘要：" + text : "";
            summary.Visibility = summary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        selector.SelectionChanged += (_, _) => Display();
        selector.SelectedIndex = Math.Max(0, chapters.FindIndex(row => row.Value?.Id == _opened?.ChapterId));
        var contents = ToolStack(selector, summary, viewer);
        if (historical.Version.Note is { Length: > 0 } note) contents.Children.Insert(0, new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        var dialog = ToolDialog($"{historical.Version.Label} · 只读", contents, "与当前稿对比");
        _historyViewer = viewer;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { _historyViewer = null; }
        if (result == ContentDialogResult.Primary)
        {
            var changes = await Task.Run(() => service.CompareVersion(historical.Version.DocumentId, historical.Version.Id));
            await ShowDiffAsync(changes);
        }
    }

    private async Task ShowDiffAsync(ImmutableArray<ChangedBlock> changes)
    {
        if (changes.IsEmpty)
        {
            await ToolDialog("版本对比", ToolStack(new TextBlock { Text = "当前稿与该版本内容一致。" }), null).ShowAsync();
            return;
        }
        var rows = changes.Select(change =>
        {
            var block = change.After ?? change.Before!;
            return new ResultRow<ChangedBlock>(change, $"{DescribeChange(change.Change)} · {Excerpt(block.Body.Plain)}");
        }).ToArray();
        var selection = new ComboBox { Header = $"变化块（{rows.Length}）", ItemsSource = rows, MaxWidth = 530 };
        var oldText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var newText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var revision = 0;
        async Task Display()
        {
            if (selection.SelectedItem is not ResultRow<ChangedBlock> row) return;
            var token = ++revision;
            info.Text = DescribeChange(row.Value.Change);
            var before = row.Value.Before?.Body.Plain ?? "";
            var after = row.Value.After?.Body.Plain ?? "";
            try
            {
                var diff = await Task.Run(() => TextDifference.Compare(before, after));
                if (token != revision) return;
                var resources = Microsoft.UI.Xaml.Application.Current.Resources;
                RenderDiff(oldText, diff.Before, (Brush)resources["OldDiffBrush"]);
                RenderDiff(newText, diff.After, (Brush)resources["NewDiffBrush"]);
            }
            catch (Exception error) { if (token == revision) info.Text = error.Message; }
        }
        selection.SelectionChanged += async (_, _) => await Display();
        selection.SelectedIndex = 0;
        var oldSide = ToolStack(new TextBlock { Text = "旧稿" }, new ScrollViewer { Height = 265, Content = oldText });
        var newSide = ToolStack(new TextBlock { Text = "当前稿" }, new ScrollViewer { Height = 265, Content = newText });
        var sides = new Grid { ColumnSpacing = 18 };
        sides.ColumnDefinitions.Add(new ColumnDefinition());
        sides.ColumnDefinitions.Add(new ColumnDefinition());
        sides.Children.Add(oldSide);
        sides.Children.Add(newSide);
        Grid.SetColumn(newSide, 1);
        await ToolDialog("版本对比", ToolStack(selection, info, sides), null).ShowAsync();
    }

    private async void Trash_Click(object sender, RoutedEventArgs e)
    {
        if (_outline is { } outline)
            await NavigateAsync(service => ShowTrashAsync(service, outline.Id, outline.Title, fromShelf: false));
    }

    private async void ShelfTrash_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        var shelf = await Task.Run(service.ReadShelf);
        RenderShelf(shelf);
        var books = shelf.Books.Where(book => book.TrashCount > 0).Select(book =>
            new ResultRow<ShelfBook>(book, $"{book.Title} · {book.TrashCount:N0} 段")).ToArray();
        if (books.Length == 0)
        {
            await ToolDialog("书架回收站", ToolStack(new TextBlock { Text = "回收站为空。" }), null).ShowAsync();
            return;
        }
        var list = new ListBox { ItemsSource = books, SelectedIndex = 0, MaxHeight = 275 };
        var dialog = ToolDialog("书架回收站", ToolStack(list), "查看作品回收站");
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is ResultRow<ShelfBook>;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is ResultRow<ShelfBook> selected)
            await ShowTrashAsync(service, selected.Value.Id, selected.Value.Title, fromShelf: true);
    });

    private async Task ShowTrashAsync(WorkspaceClient service, string doc, string title, bool fromShelf)
    {
        var entries = await Task.Run(() => service.ReadTrash(doc));
        var rows = entries.Select(item => new ResultRow<TrashEntry>(item,
            $"{item.Location} · {DateTimeOffset.FromUnixTimeMilliseconds(item.DeletedAt).LocalDateTime:MM-dd HH:mm} · {Excerpt(item.Text)}")).ToArray();
        var list = new ListBox { Height = 190, ItemsSource = rows };
        var preview = ReadOnlyText("");
        var expired = entries.Count(item => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - item.DeletedAt >= (long)TimeSpan.FromDays(30).TotalMilliseconds);
        var status = new TextBlock { Text = entries.IsEmpty ? "回收站为空。" : $"共 {entries.Length} 段" + (expired > 0 ? $"，{expired} 段已超过 30 天。" : "。") };
        var dialog = ToolDialog($"回收站 · {title}", ToolStack(status, list, preview), service.IsReadOnly ? null : "取回");
        list.SelectionChanged += (_, _) =>
        {
            var selected = list.SelectedItem as ResultRow<TrashEntry>;
            preview.Text = selected?.Value.Text ?? "";
            dialog.IsPrimaryButtonEnabled = selected is not null;
        };
        dialog.IsPrimaryButtonEnabled = false;
        list.SelectedIndex = rows.Length > 0 ? 0 : -1;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is ResultRow<TrashEntry> row)
        {
            var restored = await Task.Run(() => service.RestoreBlock(doc, row.Value.Id, row.Value.Sequence));
            if (fromShelf)
            {
                RenderShelf(await Task.Run(service.ReadShelf));
            }
            else if (restored.ParentId is { } parent && _outline?.Entries.Any(e => e.Id == parent && e.Kind == BlockKind.Chapter) == true)
            {
                await LoadWriterAsync(doc, parent);
                Editor.SelectSearchHit(restored.Id, restored.Body.Plain, 0, 0);
            }
            else RefreshProgress();
            SetNotice("段落已取回。");
        }
    }

    private ContentDialog ToolDialog(string title, StackPanel contents, string? primary)
    {
        var dialog = MakeDialog(title, contents);
        dialog.CloseButtonText = "关闭";
        dialog.PrimaryButtonText = primary ?? "";
        dialog.DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary;
        return dialog;
    }

    private static StackPanel ToolStack(params UIElement[] controls)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static TextBox ReadOnlyText(string text) =>
        new() { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = 180 };

    private static string Excerpt(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        if (line.Length <= 54) return line.Length == 0 ? "空段" : line;
        return line[..(char.IsLowSurrogate(line[54]) ? 53 : 54)] + "…";
    }

    private static string DescribeChange(BlockChange change) => string.Join("、", new[]
    {
        (BlockChange.Added, "新增"), (BlockChange.Removed, "删除"), (BlockChange.Text, "文字"),
        (BlockChange.Formatting, "格式"), (BlockChange.Metadata, "元数据"), (BlockChange.Position, "位置")
    }.Where(item => change.HasFlag(item.Item1)).Select(item => item.Item2));

    private static void RenderDiff(TextBlock target, IEnumerable<DiffRun> runs, Brush accent)
    {
        target.Inlines.Clear();
        foreach (var piece in runs)
        {
            var run = new Run { Text = piece.Text };
            if (piece.Changed) run.Foreground = accent;
            target.Inlines.Add(run);
        }
    }
}

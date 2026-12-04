using Everleaf.Client;
using System.Collections.Immutable;
using System.Globalization;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Everleaf;

public sealed partial class MainWindow
{
    private WorkspaceClient? _service;
    private BookOutline? _outline;
    private OpenChapter? _opened;
    private LibraryShelf? _shelf;
    private readonly Dictionary<string, string> _chapterInSession = new();
    private bool _navigating;
    private bool _lab;
    private bool _outlineOpen;
    private DateOnly _progressDate;
    private long _progressRequest;

    public sealed record CatalogRow(OutlineEntry Entry, string Label);
    public sealed record ReadingCard(string Id, string Title, string? SeriesId, string Badge, string Details, string Updated, bool CanEdit);
    public sealed record ReadingGroup(string Label, ReadingCard[] Items);
    public sealed record SeriesChoice(string? Id, string Label, int Count = 0, bool All = false)
    {
        public override string ToString() => Label;
    }
    private sealed record Workspace(BookOutline Outline, OpenChapter? Chapter);
    private SeriesChoice? _selectedSeries;
    private IReadOnlyList<SeriesChoice> _seriesChoices = [];
    private bool _syncingSeries;

    private bool IsShelf => IsSettings ? _settingsFromShelf : ShelfPage.Visibility == Visibility.Visible;
    private OutlineEntry? OpenOutline => _outline?.Entries.FirstOrDefault(item => item.Id == _opened?.ChapterId);
    private CatalogRow? SelectedRow => ChapterList.SelectedItem as CatalogRow;

    // 页面切换和目录命令共用此入口。保存失败时，当前会话和撤销栈仍留在原窗口。
    private async Task NavigateAsync(Func<WorkspaceClient, Task> action)
    {
        if (_service is null || IsSettings || _navigating || _opening || _closing || _exporting || _restoring) return;
        if (!Editor.DrainCommittedInput())
        {
            SetNotice("请先确认或取消输入法候选。");
            return;
        }
        _navigating = true;
        Editor.IsEnabled = false;
        SummaryInput.IsEnabled = false;
        BeatsInput.IsEnabled = false;
        try
        {
            if (_autosave is { } autosave && !await autosave.FlushAsync())
            {
                SetNotice($"保存失败，仍停留在原稿。{autosave.Error?.Message}");
                return;
            }
            await SaveOutlineDraftAsync();
            await action(_service);
        }
        catch (Exception error) { SetNotice(error.Message); }
        finally
        {
            _navigating = false;
            Editor.IsEnabled = !IsSettings && !IsShelf && _chapter is not null;
            SummaryInput.IsEnabled = _opened?.IsReadOnly == false;
            BeatsInput.IsEnabled = SummaryInput.IsEnabled;
            UpdateLayoutMode();
            if (Editor.IsEnabled && !_outlineOpen) Editor.FocusInput();
        }
    }

    private async Task LoadWriterAsync(string doc, string? chapterId = null)
    {
        var preferred = chapterId ?? _chapterInSession.GetValueOrDefault(doc);
        var service = _service!;
        var next = await Task.Run(() =>
        {
            var outline = service.ReadOutline(doc);
            var entry = outline.Entries.FirstOrDefault(item => item.Id == preferred && item.Kind == BlockKind.Chapter)
                ?? FlattenOutline(outline).FirstOrDefault(item => item.Entry.Kind == BlockKind.Chapter)?.Entry;
            return new Workspace(outline, entry is null ? null : service.OpenChapter(doc, entry.Id));
        });
        // 读取完成后才替换当前编辑会话。重新打开同一章时保留当前撤销栈。
        var sameChapter = _opened is { } previous && next.Chapter is { } incoming && previous.ChapterId == incoming.ChapterId &&
                          previous.IsReadOnly == incoming.IsReadOnly && (_autosave?.Revision ?? previous.Revision) == incoming.Revision &&
                          _chapter?.SessionId == service.Workspace.Snapshot.Editor?.SessionId;
        _outline = next.Outline;
        _opened = next.Chapter;
        _outlineOpen = false;
        ShelfPage.Visibility = Visibility.Collapsed;
        WriterPage.Visibility = Visibility.Visible;
        BookLabel.Text = next.Outline.Title;
        RailBookTitle.Text = next.Outline.Title;
        ChapterTitle.Text = next.Chapter?.Title ?? "还没有章节";
        ChapterCrumb.Text = next.Chapter?.Title ?? "";
        if (!sameChapter) AttachEditor(next.Chapter);
        RenderOutline(next.Chapter?.ChapterId);
        LoadOutlineFields();
        SetNotice(next.Chapter?.IsReadOnly == true ? "此章以只读方式打开。" : null);
        RefreshProgress();
        UpdateLayoutMode();
    }

    private void AttachEditor(OpenChapter? opened)
    {
        if (_autosave is not null) { _autosave.Changed -= ShowSaveStatus; _autosave.Dispose(); }
        _autosave = null;
        _chapter = opened is null ? null : new WorkspaceEditor(_service!.Workspace);
        EmptyWriter.Visibility = opened is null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = opened is null ? Visibility.Collapsed : Visibility.Visible;
        if (opened is not null)
        {
            _chapterInSession[opened.DocumentId] = opened.ChapterId;
            Editor.IsEnabled = true;
            Editor.OpenChapter(_chapter!, !opened.IsReadOnly);
            if (!opened.IsReadOnly)
            {
                _autosave = new WorkspaceAutosave(_service!.Workspace, DispatcherQueue);
                _autosave.Changed += ShowSaveStatus;
            }
            RefreshCounts();
        }
        else Counts.Content = "";
        Status.Text = opened is null ? "" : opened.IsReadOnly ? "只读" : "已保存";
        UpdateSaveDot();
    }

    private void ShowShelf()
    {
        WriterPage.Visibility = Visibility.Collapsed;
        ShelfPage.Visibility = Visibility.Visible;
        _outlineOpen = false;
        _focusMode = false;
        SetNotice(null);
        UpdateLayoutMode();
    }

    private void RenderShelf(LibraryShelf shelf)
    {
        _shelf = shelf;
        var bySeries = shelf.Books.ToLookup(book => book.SeriesId);
        var choices = new List<SeriesChoice> { new(null, "全部", shelf.Books.Length, All: true) };
        choices.AddRange(shelf.Series.Select(item => new SeriesChoice(item.Id, item.Name, bySeries[item.Id].Count())));
        choices.Add(new(null, "未分组", bySeries[null].Count()));
        var selected = _selectedSeries is { } current
            ? choices.FirstOrDefault(choice => choice.Id == current.Id && choice.All == current.All) ?? choices[0]
            : choices[0];
        _syncingSeries = true;
        _seriesChoices = choices;
        SeriesRail.ItemsSource = choices;
        _syncingSeries = false;
        SelectSeries(selected);
        ShelfStats.Text = $"{shelf.Books.Length:N0} 本书  ·  {shelf.Series.Length:N0} 个系列  ·  {shelf.Books.Sum(book => book.Words):N0} 字（含标点）";
        var trashCount = shelf.Books.Sum(book => (long)book.TrashCount);
        ShelfTrashCount.Text = trashCount == 0 ? "" : trashCount.ToString("N0");
        ShelfTrashNarrow.Content = trashCount == 0 ? "回收站" : $"回收站 · {trashCount:N0}";
    }

    private void SelectSeries(SeriesChoice choice)
    {
        if (_shelf is not { } shelf) return;
        _selectedSeries = choice;
        _syncingSeries = true;
        SeriesRail.SelectedItem = choice;
        _syncingSeries = false;
        var choices = _seriesChoices;
        SetChoiceFlyout(SeriesFilter, choice.All ? "全部系列" : choice.Label,
            choices.Select(item => new ChoiceMenuItem(item.Label, item.Count.ToString("N0"), item == choice)).ToArray(),
            index => SelectSeries(choices[index]));
        var bySeries = shelf.Books.ToLookup(book => book.SeriesId);
        var groups = choices
            .Where(group => !group.All && (choice.All || group.Id == choice.Id))
            .Select(group => new ReadingGroup(group.Label, bySeries[group.Id].Select(book => new ReadingCard(book.Id,
                book.Title, book.SeriesId, StringInfo.GetNextTextElement(book.Title), $"{book.ChapterCount:N0} 章 · {book.Words:N0} 字",
                book.UpdatedAt == 0 ? "" : $"更新于 {DateTimeOffset.FromUnixTimeMilliseconds(book.UpdatedAt).LocalDateTime:MM-dd HH:mm}",
                !shelf.IsReadOnly)).ToArray())).Where(group => group.Items.Length > 0).ToArray();
        ((Microsoft.UI.Xaml.Data.CollectionViewSource)Root.Resources["ShelfGroups"]).Source = groups;
        ShelfEmpty.Visibility = groups.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfEmptyText.Text = shelf.Books.IsEmpty ? "还没有作品" : "这个系列还没有作品";
        FirstBookButton.Content = shelf.Books.IsEmpty ? "写第一本书" : "在这里新建作品";
        FirstBookButton.Visibility = shelf.IsReadOnly ? Visibility.Collapsed : Visibility.Visible;
        var recent = shelf.Books.FirstOrDefault(book => book.Id == _outline?.Id);
        ResumeCard.Visibility = recent is null ? Visibility.Collapsed : Visibility.Visible;
        if (recent is not null)
        {
            ResumeSeal.Text = StringInfo.GetNextTextElement(recent.Title);
            ResumeTitle.Text = recent.Title;
            ResumeDetails.Text = _opened is null ? $"{recent.Words:N0} 字" : $"{_opened.Title} · {recent.Words:N0} 字";
        }
    }

    private static IEnumerable<CatalogRow> FlattenOutline(BookOutline outline)
    {
        var children = outline.Entries.Where(entry => entry.VolumeId is not null).ToLookup(entry => entry.VolumeId);
        foreach (var entry in outline.Entries.Where(entry => entry.VolumeId is null))
        {
            yield return new(entry, entry.Kind == BlockKind.Volume ? $"卷  {entry.Title}" : entry.Title);
            foreach (var child in children[entry.Id]) yield return new(child, $"    {child.Title}");
        }
    }

    private void RenderOutline(string? selectId)
    {
        if (_outline is null) return;
        var rows = FlattenOutline(_outline).ToArray();
        ChapterList.ItemsSource = rows;
        ChapterList.SelectedItem = rows.FirstOrDefault(row => row.Entry.Id == selectId);
    }

    private async void RefreshProgress()
    {
        if (_service is not { } service || _outline is not { } outline) return;
        var date = DateOnly.FromDateTime(DateTime.Today);
        _progressDate = date;
        var request = ++_progressRequest;
        try
        {
            var value = await Task.Run(() => service.ReadProgress(outline.Id, date));
            if (request == _progressRequest && _outline?.Id == outline.Id)
            {
                Progress.Text = $"全书 {value.Words:N0} 字  ·  今日 {value.TodayNet:+#,0;-#,0;0}";
                RailToday.Text = $"今日净增 {value.TodayNet:+#,0;-#,0;0} 字";
            }
        }
        catch (Exception)
        {
            if (request == _progressRequest)
            {
                Progress.Text = "全书统计暂不可用";
                RailToday.Text = "";
            }
        }
    }

    private async Task GoToShelfAsync(WorkspaceClient service)
    {
        if (CanRecordCloseout) await RecordMilestoneAsync(Milestone.Closeout);
        RenderShelf(await Task.Run(service.ReadShelf));
        ShowShelf();
    }

    private async void Shelf_Click(object sender, RoutedEventArgs e) => await NavigateAsync(GoToShelfAsync);
    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (_outline is { } outline) await NavigateAsync(_ => LoadWriterAsync(outline.Id));
    }
    private void SeriesFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingSeries && sender is Selector { SelectedItem: SeriesChoice choice }) SelectSeries(choice);
    }

    private void ShelfBackup_Click(object sender, RoutedEventArgs e) => BackupButton.Flyout?.ShowAt((FrameworkElement)sender);

    private void ShelfShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (_lab || IsSettings || IsShelf || _service is null || _navigating || _restoring || Editor.IsComposing) return;
        e.Handled = true;
        _ = NavigateAsync(GoToShelfAsync);
    }
    private async void BookCard_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ReadingCard book)
            await NavigateAsync(_ => LoadWriterAsync(book.Id));
    }

    private async void NewBook_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        var item = await BookDialogAsync("新建作品", "", _selectedSeries?.Id);
        if (item is null) return;
        var opened = await Task.Run(() => service.CreateBook(item.Value.Title, item.Value.Series));
        await LoadWriterAsync(opened.DocumentId, opened.ChapterId);
    });

    private async void EditBook_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ReadingCard book) return;
        await NavigateAsync(async service =>
        {
            var edit = await BookDialogAsync("编辑作品", book.Title, book.SeriesId);
            if (edit is null) return;
            await Task.Run(() => service.EditBook(book.Id, edit.Value.Title, edit.Value.Series));
            await GoToShelfAsync(service);
        });
    }

    private async void NewSeries_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        var name = await NameDialogAsync("新建系列", "");
        if (name is null) return;
        var series = await Task.Run(() => service.CreateSeries(name));
        await GoToShelfAsync(service);
        if (_seriesChoices.FirstOrDefault(item => item.Id == series.Id) is { } choice) SelectSeries(choice);
    });

    private async void NewVolume_Click(object sender, RoutedEventArgs e) => await CreateEntryAsync(BlockKind.Volume);
    private async void NewChapter_Click(object sender, RoutedEventArgs e) => await CreateEntryAsync(BlockKind.Chapter);
    private async Task CreateEntryAsync(BlockKind kind)
    {
        if (_outline is not { } outline) return;
        var selected = SelectedRow?.Entry;
        var volume = kind == BlockKind.Volume ? null : selected?.Kind == BlockKind.Volume ? selected.Id : selected?.VolumeId;
        await NavigateAsync(async service =>
        {
            var volumeName = outline.Entries.FirstOrDefault(item => item.Id == volume)?.Title;
            var name = await NameDialogAsync(kind == BlockKind.Volume ? "新建卷" :
                volumeName is null ? "在作品根目录新建章" : $"在「{volumeName}」新建章", "");
            if (name is null) return;
            var created = await Task.Run(() => service.CreateOutlineEntry(outline.Id, volume, kind, name));
            if (kind == BlockKind.Chapter) await LoadWriterAsync(outline.Id, created.Id);
            else
            {
                _outline = await Task.Run(() => service.ReadOutline(outline.Id));
                RenderOutline(created.Id);
            }
        });
    }

    private async void RenameEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_outline is not { } outline || SelectedRow is not { } selected) return;
        await NavigateAsync(async service =>
        {
            var entry = _outline!.Entries.Single(item => item.Id == selected.Entry.Id);
            var name = await NameDialogAsync("重命名", entry.Title);
            if (name is null) return;
            var revision = ExpectedOutlineRevision(entry);
            var updated = await Task.Run(() => service.EditOutlineEntry(outline.Id, entry.Id, entry.Sequence, name, entry.Summary, entry.Beats, revision));
            ApplyOutlineUpdate(entry, updated, entry.Beats);
            RenderOutline(entry.Id);
        });
    }

    private async Task OpenSelectedChapterAsync()
    {
        if (_outline is { } outline && SelectedRow?.Entry is { Kind: BlockKind.Chapter } entry)
            await NavigateAsync(_ => LoadWriterAsync(outline.Id, entry.Id));
    }
    private async void ChapterList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is CatalogRow row) ChapterList.SelectedItem = row;
        else return;
        await OpenSelectedChapterAsync();
    }
    private async void ChapterList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await OpenSelectedChapterAsync();
    }
    private async void OpenChapter_Click(object sender, RoutedEventArgs e) => await OpenSelectedChapterAsync();

    private void LoadOutlineFields()
    {
        var entry = OpenOutline;
        SummaryInput.Text = entry?.Summary ?? "";
        BeatsInput.Text = entry is null ? "" : string.Join(Environment.NewLine, entry.Beats);
        OutlineChapterTitle.Text = entry?.Title ?? "";
        RefreshBriefChips();
        RefreshComments();
    }

    private void BriefItems_SizeChanged(object sender, SizeChangedEventArgs args) => RefreshBriefChips();

    private void RefreshBriefChips()
    {
        if (BeatChipOne is null || BriefItems is null) return;
        ImmutableArray<string> beats = OpenOutline?.Beats ?? [];
        var width = BriefItems.ActualWidth;
        var limit = width >= 300 ? 3 : width >= 195 ? 2 : width >= 104 ? 1 : 0;
        var visible = Math.Min(beats.Length, limit);
        var remainder = beats.Length - visible;
        var chips = new[] { (BeatChipOne, BeatTextOne), (BeatChipTwo, BeatTextTwo), (BeatChipThree, BeatTextThree) };
        for (var index = 0; index < chips.Length; index++)
        {
            var (button, label) = chips[index];
            button.Visibility = index < visible ? Visibility.Visible : Visibility.Collapsed;
            if (index >= visible) continue;
            // 留出剩余数量的位置。宽度不足时减少可见情节点，展开入口始终可用。
            button.MaxWidth = Math.Min(148, (width - (remainder > 0 ? 34 : 0) - 5 * (visible - 1)) / visible);
            label.Text = beats[index];
            button.Tag = index;
            ToolTipService.SetToolTip(button, beats[index]);
        }
        BriefOverflow.Text = remainder > 0 ? $"+{remainder}" : "";
        BriefOverflow.Visibility = remainder > 0 && width >= 30 ? Visibility.Visible : Visibility.Collapsed;
        BriefEmpty.Visibility = beats.IsEmpty && width >= 42 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BeatChip_Click(object sender, RoutedEventArgs args)
    {
        if (!CanToggleOutline || sender is not Button { Tag: int index }) return;
        SetOutlineOpen(true);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_outlineOpen) return;
            BeatsInput.Focus(FocusState.Programmatic);
            var lines = System.Text.RegularExpressions.Regex.Matches(BeatsInput.Text, @"[^\r\n]+")
                .Where(line => !string.IsNullOrWhiteSpace(line.Value)).ToArray();
            if (index < lines.Length) BeatsInput.Select(lines[index].Index, lines[index].Length);
        });
    }

    private void RefreshComments()
    {
        Everleaf.Editor.EditorHost.DraftComment[] comments = _chapter is null ? [] : Editor.Comments;
        ChapterComments.ItemsSource = comments;
        CommentHeading.Text = comments.Length > 0 ? $"本章批注 · {comments.Length}" : "本章批注";
    }

    private void JumpComment_Click(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not Everleaf.Editor.EditorHost.DraftComment comment || _navigating || Editor.IsComposing) return;
        if (Root.ActualWidth < 1348) { _outlineOpen = false; UpdateLayoutMode(); }
        Editor.JumpToComment(comment.Id);
    }

    private void RemoveComment_Click(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is Everleaf.Editor.EditorHost.DraftComment comment && !_navigating)
            Editor.DeleteComment(comment.Id);
    }

    private ImmutableArray<string> DraftBeats() => [.. BeatsInput.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
        .Select(line => line.Trim()).Where(line => line.Length > 0)];
    private bool HasOutlineDraft => _opened is { IsReadOnly: false } && OpenOutline is { } entry &&
        (SummaryInput.Text.Trim() != (entry.Summary ?? "") || !DraftBeats().SequenceEqual(entry.Beats));

    private async Task SaveOutlineDraftAsync()
    {
        if (!HasOutlineDraft || OpenOutline is not { } entry || _outline is not { } outline || _service is not { } service) return;
        var summary = SummaryInput.Text.Trim();
        var beats = DraftBeats();
        var revision = ExpectedOutlineRevision(entry);
        var updated = await Task.Run(() => service.EditOutlineEntry(outline.Id, entry.Id, entry.Sequence,
            entry.Title, summary.Length == 0 ? null : summary, beats, revision));
        ApplyOutlineUpdate(entry, updated, beats);
        LoadOutlineFields();
    }

    private long? ExpectedOutlineRevision(OutlineEntry entry) =>
        _opened is { } opened && opened.ChapterId == entry.Id ? _autosave?.Revision ?? opened.Revision : null;

    private void ApplyOutlineUpdate(OutlineEntry entry, BlockSnapshot updated, ImmutableArray<string> beats)
    {
        var replacement = entry with { Title = updated.Body.Plain, Summary = updated.Summary, Beats = beats, Sequence = updated.Sequence };
        _outline = _outline! with { Entries = _outline.Entries.SetItem(_outline.Entries.IndexOf(entry), replacement) };
        if (_opened?.ChapterId == entry.Id)
        {
            ChapterTitle.Text = replacement.Title;
            ChapterCrumb.Text = replacement.Title;
            OutlineChapterTitle.Text = replacement.Title;
            _autosave?.AdoptRevision(updated.Sequence);
            _opened = _opened with { Title = replacement.Title, Revision = _autosave?.Revision ?? Math.Max(_opened.Revision, updated.Sequence) };
        }
    }

    private async void SaveOutline_Click(object sender, RoutedEventArgs e) =>
        await NavigateAsync(_ => Task.CompletedTask);

    private ContentDialog MakeDialog(string title, object content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = title, Content = content,
            PrimaryButtonText = "确定", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary
        };
        dialog.Opened += (_, _) =>
        {
            _openDialog = dialog;
            dialog.RequestedTheme = Root.RequestedTheme;
        };
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openDialog, dialog)) _openDialog = null;
        };
        return dialog;
    }

    private async Task<string?> NameDialogAsync(string title, string initial)
    {
        var input = new TextBox { Header = "名称", Text = initial };
        var dialog = MakeDialog(title, input);
        dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initial);
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async Task<(string Title, string? Series)?> BookDialogAsync(string title, string initial, string? seriesId)
    {
        var input = new TextBox { Header = "书名", Text = initial };
        var choices = new List<SeriesChoice> { new(null, "未分组") };
        if (_shelf is { } shelf) choices.AddRange(shelf.Series.Select(item => new SeriesChoice(item.Id, item.Name)));
        var series = new ComboBox { Header = "系列", ItemsSource = choices, SelectedItem = choices.FirstOrDefault(item => item.Id == seriesId) ?? choices[0] };
        var fields = new StackPanel { Spacing = 12 };
        fields.Children.Add(input);
        fields.Children.Add(series);
        var dialog = MakeDialog(title, fields);
        dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initial);
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? (input.Text.Trim(), (series.SelectedItem as SeriesChoice)?.Id) : null;
    }
}

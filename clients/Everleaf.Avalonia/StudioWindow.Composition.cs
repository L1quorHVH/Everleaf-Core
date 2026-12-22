using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private ComboBox Options(IEnumerable<string> values, int selected = 0) => new()
    {
        ItemsSource = values.ToArray(), SelectedIndex = selected, FontFamily = ui,
        Background = paper, BorderBrush = rule, Foreground = ink, CornerRadius = new(7),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private Control Actions(Window dialog, string confirm, Action accept) =>
        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 12, Children = { B(T("取消"), () => dialog.Close()), Primary(confirm, accept) } };

    private void BookInfo(ShelfBook item) => Run(async () =>
    {
        var d = Dialog("作品资料", 560, 620);
        var title = new TextBox { Text = item.Title, MaxLength = 150 };
        var author = new TextBox { Text = item.Author, PlaceholderText = "作者或笔名" };
        var blurb = new TextBox { Text = item.Description, PlaceholderText = "写下作品简介", Height = 98, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var series = Options(shelf.Series.Select(x => x.Name).Prepend("独立作品").Append("＋ 新建系列"),
            Array.FindIndex(shelf.Series.ToArray(), x => x.Id == item.SeriesId) + 1);
        var create = new TextBox { PlaceholderText = "系列名", IsVisible = false };
        series.SelectionChanged += (_, _) => create.IsVisible = series.SelectedIndex == shelf.Series.Length + 1;
        var cover = Options(["海岸", "山峦", "暖阳", "夜航", "麦穗"], Math.Clamp(CoverIndex(item.Id), 0, 4));
        var pin = new CheckBox { Content = T("置顶作品"), IsChecked = item.Pinned };
        var error = T("", 13, muted);
        Control Field(string label, Control field) => Row("72,*", T(label, 14, muted), field);
        var form = Stack(15, Field("书名", title), Field("作者", author), Field("简介", blurb),
            Field("系列", series), create, Field("封面", cover), pin, error);
        d.Content = Box(Rows("Auto,*,Auto", T("作品资料", 23, ink, true, serif), Scroll(Box(form, pad: new(0, 22))),
            Actions(d, "保存资料", () =>
            {
                if (string.IsNullOrWhiteSpace(title.Text) || create.IsVisible && string.IsNullOrWhiteSpace(create.Text))
                { error.Text = "请填写书名和新系列名称。"; return; }
                d.Close(true);
            })), paper, new(24));
        if (!await d.ShowDialog<bool>(this)) return;
        var index = series.SelectedIndex - 1;
        Ok(await core.SetBookDetailsAsync(item.Id, new(title.Text!, index >= 0 && index < shelf.Series.Length ? shelf.Series[index].Id : null,
            author.Text ?? "", blurb.Text ?? "", pin.IsChecked == true, create.IsVisible ? create.Text : null)));
        prefs.Covers[item.Id] = Math.Max(0, cover.SelectedIndex);
        shelf = Ok(await core.ReadShelfAsync());
        if (book?.Id == item.Id) book = Ok(await core.ReadOutlineAsync(item.Id));
        ShowShelf();
        prefs.Save(prefPath);
    });

    private async Task Arrange(ChapterChange change, string message)
    {
        RememberPosition();
        var doc = book.Id;
        var result = Ok(await core.ArrangeAsync(Current.Token, change));
        foreach (var (from, to) in result.CommentIds) CopyHint(from, to);
        pendingBackup = true;
        await OpenBook(doc, result.Opened.Chapter.ChapterId);
        Notice(message);
    }

    private void SplitHere() => Run(async () =>
    {
        var pos = editor.CaretIndex;
        if (pos <= 0 || pos >= Current.View.Text.Length) throw new ArgumentException("请将光标放在要分开的两段文字之间。");
        if (await Ask("从光标处分章 · 新章节名") is { } name)
            await Arrange(new SplitChapter(pos, name), "已分章，原摘要和情节点留在前一章。分章前的版本已保存。");
    });

    private void MergeFollowing() => Run(async () =>
    {
        var next = chapters.ElementAtOrDefault(Index + 1);
        if (next == null || chapters[Index].VolumeId != next.VolumeId) return;
        if (await ConfirmAction(this, "合并下一章？", $"将《{next.Title}》的正文、批注、摘要与情节点接到本章末尾。合并前会保存作品版本，下一章原稿放入书架回收站。", "合并章节"))
            await Arrange(new MergeNextChapter(next.Id), "已合并，原稿可在回收站找回。");
    });

    private void Clone(OutlineEntry entry) => Run(async () =>
    {
        if (await Ask("复制章节", EntryTitle(entry) + "（副本）") is not { } name) return;
        if (entry.Id != Current.ChapterId) await OpenBook(book.Id, entry.Id);
        await Arrange(new DuplicateChapter(name), "已复制正文、章纲和批注。");
    });

    private void MoveDialog(OutlineEntry entry) => Run(async () =>
    {
        var d = Dialog("移动章节", 540, 590);
        var volumes = book.Entries.Where(e => e.Kind == BlockKind.Volume).ToArray();
        var group = Options(volumes.Select(v => v.Title).Prepend("未分卷"), Array.FindIndex(volumes, v => v.Id == entry.VolumeId) + 1);
        var before = Options(["移至末尾"]);
        var list = Stack(4);
        var choices = chapters.Select(c => new CheckBox { Content = T(EntryTitle(c)), IsChecked = c.Id == entry.Id }).ToArray();
        string? Target() => group.SelectedIndex <= 0 ? null : volumes[group.SelectedIndex - 1].Id;
        OutlineEntry[] targets = [];
        void Refresh()
        {
            targets = chapters.Where((c, i) => c.VolumeId == Target() && choices[i].IsChecked != true).ToArray();
            before.ItemsSource = targets.Select(c => "放在「" + EntryTitle(c) + "」前").Prepend("移至末尾").ToArray();
            before.SelectedIndex = 0;
        }
        foreach (var item in choices) { list.Children.Add(item); item.IsCheckedChanged += (_, _) => Refresh(); }
        group.SelectionChanged += (_, _) => Refresh();
        Refresh();
        d.Content = Box(Rows("Auto,*,Auto", Stack(12, T("移动章节", 22, ink, true), Row("80,*", T("目标卷"), group),
            Row("80,*", T("插入位置"), before), T("勾选要移动的章节，保留阅读顺序", 13, muted)),
            Scroll(Box(list, pad: new(0, 12))), Actions(d, "确认移动", () => { if (choices.Any(x => x.IsChecked == true)) d.Close(true); })), paper, new(24));
        if (!await d.ShowDialog<bool>(this)) return;
        var ids = chapters.Where((_, i) => choices[i].IsChecked == true).Select(c => c.Id).ToImmutableArray();
        await Arrange(new MoveChapters(ids, Target(), before.SelectedIndex <= 0 ? null : targets[before.SelectedIndex - 1].Id), $"已移动 {ids.Length} 章。");
    });

    // Capture only the chapter icon. The rest of the row retains normal click and context-menu behavior.
    private void DragChapter(Control handle, OutlineEntry source, StackPanel list)
    {
        if (shelf.IsReadOnly) return;
        handle.Cursor = new Cursor(StandardCursorType.SizeAll);
        ToolTip.SetTip(handle, "拖到章节前或卷名上");
        Button? hovered = null;
        bool held = false;
        void Reset()
        {
            if (hovered != null) { hovered.BorderThickness = default; hovered.BorderBrush = null; }
            hovered = null;
        }
        handle.PointerPressed += (_, e) =>
        {
            if (busy || closing || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            held = true; e.Pointer.Capture(handle); e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!held) return;
            Reset();
            foreach (var row in list.Children.OfType<Button>())
            {
                if (row.Tag is not OutlineEntry target || target.Id == source.Id || !new Rect(row.Bounds.Size).Contains(e.GetPosition(row))) continue;
                hovered = row;
                row.BorderBrush = accent;
                row.BorderThickness = target.Kind == BlockKind.Volume ? new(1) : new(0, 2, 0, 0);
                break;
            }
        };
        handle.PointerCaptureLost += (_, _) => { Reset(); held = false; };
        handle.PointerReleased += (_, e) =>
        {
            if (!held) return;
            var target = hovered?.Tag as OutlineEntry;
            Reset(); held = false; e.Pointer.Capture(null); e.Handled = true;
            if (target == null) return;
            bool volume = target.Kind == BlockKind.Volume;
            Run(() => Arrange(new MoveChapters([source.Id], volume ? target.Id : target.VolumeId, volume ? null : target.Id), "章节已移动。"));
        };
    }

    private void ChapterState() => Run(async () =>
    {
        var d = Dialog("章节状态", 400, 245);
        var state = Options(["草稿 / 写作中", "待修改", "已完成"], (int)Current.ChapterStatus);
        d.Content = Box(Rows("Auto,*,Auto", T("章节状态", 21, ink, true), Box(state, pad: new(0, 16)),
            Actions(d, "确认状态", () => d.Close(true))), paper, new(24));
        if (await d.ShowDialog<bool>(this) && state.SelectedIndex >= 0 && (int)Current.ChapterStatus != state.SelectedIndex)
            await Arrange(new ChangeChapterStatus((BlockStatus)state.SelectedIndex), "章节状态已更新。");
    });

    private void Closeout() => Run(async () =>
    {
        var checkpoint = Ok(await core.CreateMilestoneAsync(Current.Token, Milestone.Closeout));
        versions = Ok(await core.ReadVersionsAsync(book.Id));
        Panel(2);
        Notice(checkpoint == null ? "今天已经保存过收工版本。" : "已保存今天的收工版本。");
    });
}

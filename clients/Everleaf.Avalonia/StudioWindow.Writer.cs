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

internal sealed partial class StudioWindow
{
    private string EntryTitle(OutlineEntry entry) => entry.Id == Current.ChapterId ? Current.Metadata.Title : entry.Title;
    private int Index => Array.FindIndex(chapters, x => x.Id == Current.ChapterId);
    private int CoverIndex(string id) => prefs.Covers.GetValueOrDefault(id, 1);
    private void Navigation(string? reveal = null)
    {
        var label = B(Row("Auto,*,Auto", Cover(book.Id, 40, 55), Box(Stack(5, T(book.Title, 17, ink, true),
            T($"{chapters.Length} 章 · {(book.Entries.Any(x => x.Kind == BlockKind.Volume) ? "分卷手稿" : "手稿")}", 12, muted)), pad: new(13, 0)), Glyph("switch")),
            () => Run(ToShelf), "打开书架", true);
        label.Margin = new(14, 20, 14, 23);
        var search = B(Row("Auto,*,Auto", Glyph("search", muted, 16), Box(T("搜索全书", 13, muted), pad: new(10, 0)),
            Edge(Box(T("Ctrl K", 12, muted), pad: new(5, 1)), rule, new(1))), Search, "搜索全书 · Ctrl K", true);
        search.Margin = new(20, 0); search.Height = 38; search.Background = paper; search.BorderBrush = rule; search.BorderThickness = new(1);
        var tools = Box(Row("*,Auto", T("目 录", 13, muted, true), I("fold", "展开或收起全部卷", () =>
        {
            if (folded.Count != 0) folded.Clear(); else foreach (var v in book.Entries.Where(e => e.Kind == BlockKind.Volume)) folded.Add(v.Id); Navigation();
        })), pad: new(24, 21, 14, 8));
        var list = Stack(3); Button? selected = null;
        void Entry(OutlineEntry entry)
        {
            bool current = entry.Id == Current.ChapterId;
            var title = EntryTitle(entry);
            var row = Row("24,*", Box(Glyph(current ? "edit" : entry.State == BlockStatus.Done ? "done" : "summary",
                current ? accent : muted, 15), Brushes.Transparent), T(title, 14, current ? accent : ink, current));
            DragChapter(row.Children[0], entry, list);
            var b = B(row, () => Run(() => OpenBook(book.Id, entry.Id)), title, true);
            b.Height = 39; b.Padding = new(entry.VolumeId == null ? 14 : 33, 0, 9, 0);
            if (current) b.Background = active;
            if (reveal == null ? current : reveal == entry.Id) selected = b;
            AttachOutlineMenu(b, entry);
            list.Children.Add(b);
        }
        var groups = chapters.ToLookup(c => c.VolumeId);
        foreach (var entry in groups[null]) Entry(entry);
        foreach (var v in book.Entries.Where(e => e.Kind == BlockKind.Volume))
        {
            bool collapsed = folded.Contains(v.Id);
            var volume = B(Row("21,25,*", Glyph(collapsed ? "next" : "down", muted, 14),
                Glyph("folder"), T(v.Title, 14, ink, true)),
                () => { if (!folded.Add(v.Id)) folded.Remove(v.Id); Navigation(); }, v.Title, true);
            volume.Height = 44; volume.Padding = new(13, 0);
            if (reveal == v.Id) selected = volume;
            AttachOutlineMenu(volume, v);
            list.Children.Add(volume);
            if (!collapsed) foreach (var e in groups[v.Id]) Entry(e);
        }
        var brand = Box(Row("*,Auto", Logo(), I("left", "收起目录", () => { showLeft = false; ResizeStudio(); })), pad: new(24, 0, 16, 0));
        brand.Height = 64; brand.VerticalAlignment = VerticalAlignment.Center; brand.Child!.VerticalAlignment = VerticalAlignment.Center;
        var art = navArt = new Image
        {
            Source = coast,
            Stretch = Stretch.UniformToFill,
            OpacityMask = Fade(),
            Opacity = prefs.Theme == "夜航" ? .62 : 1,
            Height = Math.Clamp(ClientSize.Height * .26, 108, left.Width),
            IsVisible = CoverIndex(book.Id) == 0 && ClientSize.Height > 670
        };
        left.Child = Edge(Rows("Auto,*,Auto", Stack(0, brand, label, search, tools), Scroll(Box(list, pad: new(13, 0, 13, 8))), art), rule, new(0, 0, 1, 0), rail);
        if (selected != null) Dispatcher.UIThread.Post(() => selected.BringIntoView(), DispatcherPriority.Loaded);
    }
    private void Header()
    {
        var path = Line(4);
        if (!focus)
        {
            if (!showLeft) path.Children.Add(I("left", "展开目录", () => { showLeft = true; showRight = tier == 2 && showRight; ResizeStudio(); }));
            if (tier > 0)
            {
                path.Children.Add(B(Line(7, Glyph("library"), T("书架", 13, muted)), () => Run(ToShelf)));
                path.Children.Add(Glyph("next", muted, 12));
            }
            var t = T(book.Title, 13, muted); t.MaxWidth = 124;
            path.Children.Add(B(t, () => Run(ToShelf)));
            var vol = book.Entries.FirstOrDefault(e => e.Id == chapters[Index].VolumeId);
            if (vol != null && ClientSize.Width > 700) { path.Children.Add(Glyph("next", muted, 12)); var v = T(vol.Title.Replace("　", " · "), 13); v.MaxWidth = 130; path.Children.Add(v); }
        }
        var tools = Line(7, B(T("Aa", 21, ink, false, Roman), Appearance, "排版与外观"),
            B(Line(6, Glyph("focus", ink), T(focus ? "退出专注" : "专注")), ToggleFocus, "Ctrl Shift F"));
        tools.Children.Add(ClientSize.Width >= 700
            ? B(Line(6, Glyph("settings"), T("设置")), Settings, "设置")
            : I("settings", "设置", Settings));
        if (!focus)
        {
            tools.Children.Insert(0, ClientSize.Width < 980
                ? I("creative", "创作空间", () => Run(() => EnterCreative(0)))
                : B(Line(6, Glyph("creative", accent), T("创作空间", 14, accent, true)), () => Run(() => EnterCreative(0)), "创作空间"));
            tools.Children.Add(Separator());
            tools.Children.Add(I("right", "章节侧栏", () => { showRight = !showRight; if (tier == 0) showLeft = false; ResizeStudio(); }, showRight));
            tools.Children.Add(I("more", "更多操作", More));
        }
        var bar = Row("*,Auto", path, tools); bar.VerticalAlignment = VerticalAlignment.Center; path.ClipToBounds = true;
        header.Child = Edge(bar, rule, new(0, 0, 0, focus ? 0 : 1), paper, new(23, 0));
    }

    private void ChapterTitle()
    {
        bool done = Current.ChapterStatus == BlockStatus.Done;
        var state = B(Line(5, Glyph(done ? "done" : "edit", accent, 13), T(done ? "已完成" : Current.ChapterStatus == BlockStatus.Revised ? "待修改" : Current.View.Text.Length == 0 ? "草稿" : "写作中", 12, accent)), done ? ChapterState : () => Run(async () =>
        {
            Ok(await core.MarkChapterDoneAsync(Current.Token)); ChapterTitle(); Navigation();
        }), done ? "修改章节状态" : "标记为完成并保存版本");
        state.MinHeight = 25; state.Background = active;
        var name = Wrap(Current.Metadata.Title, Math.Clamp(ClientSize.Width * .0265, 31, 45), ink, 56);
        name.FontFamily = serif; name.FontWeight = FontWeight.Bold; name.LetterSpacing = 2;
        var wave = new Avalonia.Controls.Shapes.Path
        {
            Width = 58,
            Height = 12,
            Stroke = accent,
            StrokeThickness = 1.55,
            HorizontalAlignment = HorizontalAlignment.Left,
            Data = Geometry.Parse("M1 4Q5.5 0 10 4T19 4T28 4T37 4T46 4T55 4M1 9Q5.5 5 10 9T19 9T28 9T37 9T46 9T55 9")
        };
        var volume = book.Entries.FirstOrDefault(e => e.Id == chapters[Index].VolumeId);
        var category = T(volume?.Title ?? "正文", 14, accent);
        category.MaxWidth = Math.Max(110, Math.Min(310, ClientSize.Width * .32));
        var caption = Line(14, category, new Border { Width = 26, Height = 1, Background = accent, Opacity = .5 }, state);
        heading.Child = Stack(0, caption,
            Box(name, pad: new(0, 12, 0, 20)), Box(wave, pad: new(0, 0, 0, 31)));
    }
    private void Footer()
    {
        saved = T("", 12, muted);
        // Reserve the time label so an autosave cannot move the selection button during a click.
        saved.MinWidth = ClientSize.Width >= 850 ? 116 : 55;
        wordLabel = T("", 12, muted); timeLabel = T("", 12, muted);
        timeLabel.IsVisible = ClientSize.Width >= 670;
        selectionAction = B(Line(5, Glyph("note", accent, 15), T("批注", 13, accent)), AddNote, "添加批注 · Ctrl+M");
        selectionAction.Background = active;
        UpdateSelectionAction();
        var row = Row("*,Auto", Line(6, Glyph("check", accent, 16), saved, selectionAction), Line(8, wordLabel, Separator(), timeLabel,
            I("minus", "缩小", () => Zoom(-5)), B(T($"{zoom}%", 12, muted), () => Zoom(100 - zoom), "默认字号"), I("plus", "放大", () => Zoom(5))));
        row.VerticalAlignment = VerticalAlignment.Center;
        footer.Child = Edge(row, rule, new(0, focus ? 0 : 1, 0, 0), paper, new(26, 0, 16, 0));
    }
    private void Zoom(int amount) { prefs.Zoom = Math.Clamp(prefs.Zoom + amount, 80, 140); Typography(); Footer(); Metrics(); }
    private void Typography()
    {
        double size = 19 * prefs.Zoom / 100;
        article.MaxWidth = 34 * size;
        editor.FontFamily = prefs.Sans ? ui : serif;
        // A single editable TextPresenter has uniform leading. Account for the prototype's inter-paragraph gaps.
        editor.FontSize = size; editor.LineHeight = size * (prefs.Spacing + .59);
        editor.Foreground = ink; editor.CaretBrush = accent;
        editor.SelectionBrush = Brush(prefs.Theme == "夜航" ? "#396554" : "#b6ddcb");
        // The normal foreground already has contrast on both selection colors. A separate
        // foreground forces shaping overrides for the selected range on every caret move.
        editor.SelectionForegroundBrush = null;
        marks.Attach(editor, () => Current, () => focus, paper, amber, prefs);
    }
    private void Details()
    {
        commentCards = CommentCards().ToArray();
        var buttons = new[] { "章纲", "批注", "版本" }.Select((name, i) =>
        {
            var label = T(name, 14, i == tab ? accent : muted, i == tab);
            Control face = i == 1 ? Line(6, label, Box(T(commentCards.Length.ToString(), 12, muted), hover, new(5, 0), 5)) : label;
            var b = B(face, () => SelectTab(i), name, stretch: true);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Height = 63;
            var underline = new Border { Width = 34, Height = 2, Background = accent, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = i == tab, IsHitTestVisible = false };
            return new Grid { Children = { Edge(b, rule, new(0, 0, 0, 1)), underline } };
        }).ToArray();
        var content = Stack(0);
        Control Section(string icon, string title, Button? extra = null) => Row("*,Auto", Line(9, Glyph(icon, accent), T(title, 15, ink, true)), extra ?? new Button { IsVisible = false });
        Button DeleteButton(string name, Action delete, int top)
        {
            var b = I("trash", name, delete);
            b.VerticalAlignment = VerticalAlignment.Top;
            b.Margin = new(2, top, 0, 0);
            b.IsEnabled = !Current.IsReadOnly;
            return b;
        }
        var meta = Current.Metadata;
        if (tab == 0)
        {
            content.Children.Add(Section("summary", "本章摘要", I("edit", "编辑摘要", () => EditSummary())));
            content.Children.Add(Box(Wrap(meta.Summary ?? "还没有摘要。", 14, ink, 27.7), pad: new(0, 12, 0, 26)));
            content.Children.Add(Edge(Section("beats", "情节点", I("plus", "添加情节点", () => EditBeat(-1))), rule, new(0, 1, 0, 0), pad: new(0, 22, 0, 15)));
            for (int i = 0; i < meta.Beats.Length; i++)
            {
                int index = i;
                var dot = new Border
                {
                    Width = 9,
                    Height = 9,
                    CornerRadius = new(9),
                    BorderBrush = accent,
                    BorderThickness = new(1.4),
                    Background = BeatAt(i).Done ? accent : side,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new(0, 8, 0, 0)
                };
                var line = new Border { Width = 1, Background = accent, Opacity = .32, Margin = new(0, 12, 0, -12), IsVisible = i < meta.Beats.Length - 1 };
                var beat = B(Wrap(meta.Beats[i], 14, ink, 26), () => EditBeat(index), "编辑情节点", true);
                beat.Padding = new(0); beat.VerticalAlignment = VerticalAlignment.Top; beat.MinHeight = 0;
                var indicator = B(new Grid { Children = { line, dot } }, () => BeatActions(index), "情节点进度与定位");
                indicator.Padding = new(0); indicator.Width = 20; indicator.VerticalAlignment = VerticalAlignment.Stretch;
                indicator.VerticalContentAlignment = VerticalAlignment.Stretch;
                if (BeatAt(i).Done) beat.Opacity = .62;
                content.Children.Add(Row("20,*,Auto", indicator,
                    Box(beat, pad: new(10, 0, 0, 22)), DeleteButton("删除情节点", () => DeleteBeat(index), -3)));
            }
        }
        else if (tab == 1)
        {
            content.Children.Add(Section("note", "本章批注", I("plus", "新增批注", AddNote)));
            content.Children.Add(B(T("全书批注与大纲", 14, accent), BookReview, "全书批注与大纲", true));
            foreach (var item in commentCards)
            {
                var b = B(Stack(8, Edge(Wrap(item.Quote, 13, muted, 24), Brush(ReviewStyle.ColorFor(prefs, item.Id)), new(2, 0, 0, 0), pad: new(10, 0)),
                    Wrap(NoteLabel(item.Id, item.Text))), () => LocateComment(item.Id), "回到原文", true);
                b.Padding = new(0, 14);
                var row = Row("*,Auto", b, Stack(3, I("edit", "编辑批注", () => ManageNote(item.Id)), DeleteButton("删除批注", () => DeleteNote(item.Id), 10)));
                content.Children.Add(Edge(row, rule, new(0, 0, 0, 1)));
            }
            content.Children.Add(Box(Wrap("选中正文，按 Ctrl + M 添加批注。", 13, muted), pad: new(0, 14)));
        }
        else
        {
            content.Children.Add(Row("*,Auto", Section("history", "作品版本"), I("plus", "保存新版本", NewVersion)));
            content.Children.Add(B(T("保存今日收工版本", 14, accent), Closeout, "保存今日收工版本", true));
            content.Children.Add(B(Line(7, Glyph("trash", accent, 15), T("段落回收站", 14, accent)), ParagraphTrash, "段落回收站", true));
            content.Children.Add(Wrap("点击版本，对照并找回当前章。", 13, muted, 22));
            foreach (var version in versions)
            {
                var b = B(Stack(6, Wrap(version.Label), T(DateTimeOffset.FromUnixTimeMilliseconds(version.CreatedAt).ToLocalTime().ToString("yyyy-MM-dd  HH:mm"), 12, muted)),
                    () => ReadVersion(version), "对照版本 · " + version.Label, stretch: true);
                b.Padding = new(0, 12); content.Children.Add(Edge(b, rule, new(0, 0, 0, 1)));
            }
            if (versions.IsEmpty) content.Children.Add(Wrap("还没有保存版本。", 13, muted));
            if (versions.Length > 0 && versions.Length % 80 == 0)
                content.Children.Add(B(T("更早的版本", 14, accent), () => Run(async () =>
                {
                    var older = Ok(await core.ReadVersionsAsync(book.Id, versions.Length));
                    if (older.IsEmpty) { Notice("已经是最早的版本。"); return; }
                    versions = versions.AddRange(older); Details();
                })));
        }
        daily = T("", 24, accent, true, Roman); percent = T("", 12, muted);
        meter = new Border { Height = 5, Background = accent, CornerRadius = new(4), HorizontalAlignment = HorizontalAlignment.Left };
        var progress = Stack(10, Row("*,Auto", B(Line(8, Glyph("target", accent), T("今日写作", 15, ink, true), Glyph("next", accent, 12)),
            () => Run(() => EnterCreative(3)), "写作统计", true), I("edit", "每日目标", Goal)), Row("Auto,*,Auto", daily, T($"  / {prefs.Goal:N0} 字", 12, muted), percent), Box(meter, rule, radius: 4));
        right.Child = Edge(Rows("64,*,Auto", Row("*,*,*", buttons), Scroll(Box(content, pad: new(24, 28, 24, 15))),
            Box(Edge(progress, rule, new(0, 1, 0, 0), pad: new(0, 19, 0, 24)), pad: new(24, 0))), rule, new(1, 0, 0, 0), side);
        Metrics();
    }
}

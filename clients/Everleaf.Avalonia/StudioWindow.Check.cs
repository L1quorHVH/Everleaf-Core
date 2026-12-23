using Avalonia;
using Avalonia.Media.Imaging;
using Everleaf.Hosting;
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
    // Render real desktop controls and exercise a disposable library; never load the user's library.
    private async Task CheckDesktop(string dest)
    {
        static void Assert(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        async Task Shot(string name, Control? content = null)
        {
            await Task.Delay(400);
            content ??= surface;
            content.UpdateLayout();
            var size = content.Bounds.Size;
            using var target = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height), new Vector(96, 96));
            target.Render(content); target.Save(Path.Combine(dest, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        static void Click(Window window, string label)
        {
            var command = window.GetVisualDescendants().OfType<Button>().First(b =>
                b.IsEffectivelyVisible && b.IsEnabled && (Avalonia.Automation.AutomationProperties.GetName(b) == label ||
                b.Content is TextBlock t && t.Text == label));
            command.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        static async Task WaitFor(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 160 && !ready(); i++) await Task.Delay(40);
            Assert(ready(), reason);
        }
        static async Task<Window> Child(Window owner)
        {
            await WaitFor(() => owner.OwnedWindows.OfType<Window>().Any(w => w.IsVisible), "未显示预期的窗口");
            await Task.Delay(120);
            return owner.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
        }
        Assert(Current.Metadata.Title == "潮水带回的信" && Comments().Count() == 2, "示例与批注");
        Assert(Index == 6 && Comments().First().Quote == "像一枚忘了从地图上拔掉的图钉", "卷章顺序和批注引文");
        await Shot("writing");
        editor.Focus();
        editor.SelectionStart = 1;
        editor.SelectionEnd = 8;
        var writingMenu = editor.ContextMenu!;
        editor.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await Shot("writing-menu", writingMenu);
        Assert(writingMenu.IsOpen && writingMenu.Items.OfType<MenuItem>().Count(m => m.IsEnabled) == 6 &&
            wordLabel.Text!.StartsWith("选中 ") && editor.SelectedText == Current.View.Text[1..8], "正文菜单与选区统计");
        writingMenu.Close();
        editor.SelectionStart = editor.SelectionEnd = 0;
        async Task MenuShot(string title, string file)
        {
            var row = left.GetVisualDescendants().OfType<Button>().Single(b =>
                b.ContextMenu != null && Avalonia.Automation.AutomationProperties.GetName(b) == title);
            var menu = row.ContextMenu!;
            row.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            await Shot(file, menu);
            Assert(menu.IsOpen && menu.Items.OfType<MenuItem>().Count() >= 5 && menu.Bounds.Height > 140, "右键菜单可见且包含管理操作");
            menu.Close();
        }
        await MenuShot(Current.Metadata.Title, "chapter-menu");
        await MenuShot("第二卷　归航", "volume-menu");
        await ToShelf(); await Shot("shelf");
        var settings = ShowSettings();
        var dialog = OwnedWindows.OfType<Window>().Single();
        await Shot("settings", (Control)dialog.Content!);
        Click(dialog, "备份与恢复");
        await WaitFor(() => Copies().Any(), "启动自动备份");
        await Shot("backups", (Control)dialog.Content!);
        dialog.Close();
        await settings;
        using var sample = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("第一章 离岸\r\n" + Sample + "\n第二章 灯塔\n海风吹来。"));
        var preview = PreviewImport(sample, "雾港来信.txt");
        dialog = OwnedWindows.OfType<Window>().Single();
        await Shot("import", (Control)dialog.Content!);
        dialog.Close();
        await preview;
        Assert(Ok(await core.ReadShelfAsync()).Books.Length == 5, "取消导入不创建作品");
        await OpenBook(prefs.LastBook!);
        Panel(1); await Shot("notes");
        prefs.Theme = "夜航"; Palette(); ToggleFocus(); editor.CaretIndex = 90;
        reader.Offset = default;
        await Shot("focus");
        prefs.Theme = "暖纸"; Palette(); ToggleFocus(); Panel(0);
        Width = 820; Height = 820; await Shot("compact");
        var initial = Current.Content.Text;
        var doc = book.Id; var chapter = Current.ChapterId;
        editor.CaretIndex = initial.Length;
        editor.Focus();
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "续写𠮷。" });
        Assert(Current.Content.Text == initial + "续写𠮷。", "原生文本提交");
        Command(new UndoEdit()); Assert(Current.Content.Text == initial, "撤销");
        Command(new RedoEdit()); Assert(Current.Content.Text.EndsWith("续写𠮷。"), "重做");
        editor.CaretIndex = Current.Content.Text.Length;
        editor.SelectedText = "\n";
        editor.SelectedText = "下一段";
        Assert(Current.Content.Paragraphs.Last().Text == "下一段", "分段");
        for (int i = 0; i < 60 && Current.IsDirty; i++) await Task.Delay(100);
        Assert(!Current.IsDirty, "空闲自动保存");
        Assert(reader.Offset.Y > 0, "光标滚动跟随");
        Update(Current.Metadata with { Summary = "新的摘要" });
        var caretBefore = editor.CaretIndex;
        var scrollBefore = reader.Offset.Y;
        await OpenBook(doc, chapters[5].Id);
        await OpenBook(doc, chapter);
        await Task.Delay(150);
        Assert(caretBefore > 0 && editor.CaretIndex == caretBefore && Math.Abs(reader.Offset.Y - scrollBefore) < 2, "切章恢复光标和滚动位置");
        Assert(Current.Content.Text.EndsWith("续写𠮷。\n下一段") && Comments().Count() == 2, "切章保留正文与批注");
        Assert(Ok(await core.SearchAsync(doc, "下一段")).Body.Length == 1, "检索");
        var version = Ok(await core.CreateNamedVersionAsync(doc, "回归检查"));
        Assert(Ok(await core.ReadVersionAsync(doc, version.Id)).Blocks.Any(b => b.Body.Plain.Contains("下一段")), "版本正文");
        await ToShelf();
        var blank = Ok(await core.CreateBookAsync("空白书架写作测试")).Editor!;
        await OpenBook(blank.DocumentId, blank.ChapterId);
        editor.Focus();
        editor.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "首段内容" });
        Assert(Current.Content.Text == "首段内容", "空白作品录入");
        Annotate(0, 2, "检查引文");
        Assert(Comments().Single().Quote == "首段", "新增批注");
        var testDoc = book.Id;
        var originalChapter = Current.ChapterId;
        var snapshot = Ok(await core.CreateNamedVersionAsync(testDoc, "修改前"));
        editor.CaretIndex = editor.Text!.Length;
        editor.SelectedText = "，补写的文字";
        await ScheduledBackup();
        Assert(Copies().Length >= 2, "有改动时定时备份");
        var compare = CompareChapter(snapshot);
        var comparison = await Child(this);
        await Shot("compare", (Control)comparison.Content!);
        Click(comparison, "恢复为新章节");
        Click(await Child(this), "确定");
        await compare;
        Assert(Current.ChapterId != originalChapter && Current.View.Text == "首段内容" && Comments().Single().Quote == "首段", "旧稿副本保留批注");
        await OpenBook(testDoc, originalChapter);
        Assert(Current.View.Text == "首段内容，补写的文字", "原章不变");
        var menu = editor.ContextMenu!;
        editor.SelectionStart = editor.SelectionEnd = 0;
        editor.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await WaitFor(() => menu.IsOpen, "删除段落菜单");
        var delete = menu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "删除当前段落"));
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Click(await Child(this), "删除段落");
        await WaitFor(() => !busy && Current.View.Text == "", "整段移入回收站");
        ParagraphTrash();
        var trash = await Child(this);
        await Shot("paragraphs", (Control)trash.Content!);
        Click(trash, "恢复段落");
        await WaitFor(() => !busy && Current.View.Text == "首段内容，补写的文字", "段落已恢复");
        Assert(Comments().Single().Quote == "首段", "恢复段落批注");

        async Task<Window> BackupSettings()
        {
            Settings();
            var s = await Child(this);
            Click(s, "备份与恢复");
            await Task.Delay(160);
            return s;
        }
        var backupSettings = await BackupSettings();
        Click(backupSettings, "立即备份");
        await WaitFor(() => Copies().Any(f => f.Name.StartsWith("Everleaf-manual-")) && ((Control)backupSettings.Content!).IsEnabled, "手动备份完成");
        Click(backupSettings, "取消");
        await WaitFor(() => !busy, "关闭设置");
        editor.CaretIndex = Current.View.Text.Length;
        editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex;
        editor.SelectedText = "未备份的改动";
        var emergency = await SaveEmergencyText(dest, Current);
        Assert((await File.ReadAllTextAsync(emergency)).EndsWith("未备份的改动"), "无需提交即可另存当前稿");
        File.Delete(emergency);
        backupSettings = await BackupSettings();
        Click(backupSettings, "从备份恢复");
        var picker = await Child(backupSettings);
        await Shot("restore", (Control)picker.Content!);
        Click(picker, "选择备份");
        Click(await Child(backupSettings), "取消");
        Assert(Current.View.Text.EndsWith("未备份的改动"), "取消不改变稿件");
        Click(backupSettings, "从备份恢复");
        Click(await Child(backupSettings), "选择备份");
        Click(await Child(backupSettings), "确认恢复");
        await WaitFor(() => !busy && showingShelf && book == null, "恢复后回到书架");
        var safety = Copies().Single(f => f.Name.StartsWith("before-restore-"));
        var verification = Path.Combine(folder, "verify", "data.db");
        var undo = Ok(await EverleafRuntime.RecoverAsync(new(verification), safety.FullName));
        await using (var preserved = undo.Workspace)
        {
            Assert(Ok(await preserved.OpenChapterAsync(testDoc, originalChapter)).Editor!.View.Text.EndsWith("未备份的改动"),
                "恢复前备份确实包含尚未显式保存的内容");
        }
        await OpenBook(testDoc, originalChapter);
        Assert(Current.View.Text == "首段内容，补写的文字", "手动备份恢复内容");
        Update(Current.Metadata with { Beats = ["核对时间线"] });
        BeatActions(0);
        var progress = await Child(this);
        foreach (var choice in progress.GetVisualDescendants().OfType<CheckBox>()) choice.IsChecked = true;
        Click(progress, "保存进度");
        await WaitFor(() => !busy, "保存情节点进度");
        Assert(BeatAt(0).Done && BeatAt(0).Paragraph != null, "关联段落并记录进度");
        var oldText = Current.View.Text;
        await Arrange(new SplitChapter(4, "下篇"), "分章");
        Assert(Current.View.Text == oldText[4..], "分章后打开后半章");
        var second = Current.ChapterId;
        var volume = Ok(await core.CreateVolumeAsync(testDoc, "整理卷"));
        await Arrange(new MoveChapters([originalChapter, second], volume.Id), "跨卷");
        await OpenBook(testDoc, originalChapter);
        Assert(chapters[Index + 1].Id == second, "移动顺序");
        await Arrange(new MergeNextChapter(second), "合并");
        Assert(Current.View.Text == oldText[..4] + "\n" + oldText[4..], "合并后保持段落");
        Annotate(1, 7, "跨段测试");
        Assert(Comments().Any(x => x.Quote == Current.View.Text[1..7]), "跨段引文");
        Panel(1);
        BookReview();
        var review = await Child(this);
        await Shot("review", (Control)review.Content!);
        review.Close();
        await WaitFor(() => !busy, "全书批注");
        MoveDialog(chapters[Index]);
        var move = await Child(this);
        await Shot("move", (Control)move.Content!);
        move.Close();
        await WaitFor(() => !busy, "移动章节取消");
        var linked = Comments().Single(c => c.Text == "跨段测试");
        ManageNote(linked.Id);
        var noteDialog = await Child(this);
        var noteFields = noteDialog.GetVisualDescendants().OfType<TextBox>().ToArray();
        noteFields[0].Text = "核对原文";
        noteFields[1].Text = "伏笔";
        noteDialog.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
        await Shot("edit-note", (Control)noteDialog.Content!);
        Click(noteDialog, "保存批注");
        await WaitFor(() => !busy, "编辑批注");
        Assert(Comments().Any(x => x.Id == linked.Id && x.Text == "核对原文") &&
            prefs.Notes[linked.Id] is { Category: "伏笔", Resolved: true }, "编辑分类与状态");
        var bookExport = ShowBookExport();
        var exportDialog = await Child(this);
        var selectors = exportDialog.GetVisualDescendants().OfType<ComboBox>().ToArray();
        selectors[0].SelectedIndex = 1;
        selectors[^1].SelectedIndex = 2;
        await Shot("export", (Control)exportDialog.Content!);
        Click(exportDialog, "取消");
        await bookExport;
        var exportData = Ok(await core.PrepareBookExportAsync(testDoc, originalChapter));
        var prepared = Ok(Formats.Prepare(exportData, new("everleaf.docx")));
        var exported = Path.Combine(dest, "test-output.docx");
        await WriteExportFile(exported, ".docx", async stream => { Ok(await prepared.WriteAsync(stream)); });
        var bytes = await File.ReadAllBytesAsync(exported);
        var imported = ManuscriptImport.Parse(bytes, "test.docx");
        Assert(imported.Chapters.Length == chapters.Length && imported.Chapters.Last().Volume == "整理卷", "Word 卷章回读");
        using var sampleWord = new MemoryStream(bytes);
        var wordPreview = PreviewImport(sampleWord, "测试文稿.docx");
        var wp = await Child(this);
        await Shot("word-import", (Control)wp.Content!);
        wp.Close(); await wordPreview;
        try
        {
            await WriteExportFile(exported, ".docx", _ => throw new IOException("写入中断"));
            throw new Exception("应当拒绝失败的导出");
        }
        catch (IOException) { Assert(Enumerable.SequenceEqual(bytes, await File.ReadAllBytesAsync(exported)), "输出失败保留已有文件"); }
        File.Delete(exported);
        await ToShelf();
        BookInfo(shelf.Books.Single(b => b.Id == testDoc));
        var info = await Child(this);
        await Shot("book-info", (Control)info.Content!);
        info.Close();
        await WaitFor(() => !busy, "关闭资料窗口");
        await OpenBook(doc, chapter);
        timer.Stop();
        Ok(await core.TryCloseAsync());
        await using (var reopened = Ok(await EverleafRuntime.OpenAsync(new(Path.Combine(folder, "data.db")))))
        {
            var restored = Ok(await reopened.OpenChapterAsync(doc, chapter)).Editor!;
            Assert(restored.Metadata.Summary == "新的摘要" && restored.Content.Text.EndsWith("下一段"), "关闭后重开");
        }
        using (var migration = await Task.Run(() => Everleaf.Core.Storage.WinUiMigration.Inspect(Path.Combine(folder, "data.db"))))
        {
            var copy = await Task.Run(() => migration.SaveCopy(dest));
            await using var duplicate = Ok(await EverleafRuntime.OpenAsync(new(Path.Combine(copy, "data.db"))));
            Assert(Ok(await duplicate.OpenChapterAsync(testDoc, originalChapter)).Editor!.View.Text == oldText[..4] + "\n" + oldText[4..], "迁移副本重开");
        }
        File.WriteAllText(Path.Combine(dest, "pass.txt"), "PASS: desktop, writing menu, selection count, outline menus, shelf, settings, import cancellation, notes, focus, narrow, text input, undo/redo, split, autosave, scrolling, resume position, switch, search, version copy, automatic and manual backup, paragraph restore, library restore, split and merge chapters, batch move, review, DOCX roundtrip, export failure, book details, migrated copy, note editing, beat progress, blank book, comment, reopen");
        closed = true; Close();
    }
}

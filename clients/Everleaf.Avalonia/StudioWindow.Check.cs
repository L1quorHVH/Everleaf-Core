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
        Assert(Current.Metadata.Title == "潮水带回的信" && Comments().Count() == 2, "示例与批注");
        Assert(Index == 6 && Comments().First().Quote == "像一枚忘了从地图上拔掉的图钉", "卷章顺序和批注引文");
        await Shot("writing");
        editor.Focus();
        editor.SelectionStart = 1;
        editor.SelectionEnd = 8;
        var writingMenu = editor.ContextMenu!;
        editor.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        await Shot("writing-menu", writingMenu);
        Assert(writingMenu.IsOpen && writingMenu.Items.OfType<MenuItem>().Count(m => m.IsEnabled) == 5 &&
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
        await OpenBook(doc, chapter);
        timer.Stop();
        Ok(await core.TryCloseAsync());
        await using (var reopened = Ok(await EverleafRuntime.OpenAsync(new(Path.Combine(folder, "data.db")))))
        {
            var restored = Ok(await reopened.OpenChapterAsync(doc, chapter)).Editor!;
            Assert(restored.Metadata.Summary == "新的摘要" && restored.Content.Text.EndsWith("下一段"), "关闭后重开");
        }
        File.WriteAllText(Path.Combine(dest, "pass.txt"), "PASS: desktop, writing menu, selection count, outline menus, shelf, settings, import cancellation, notes, focus, narrow, text input, undo/redo, split, autosave, scrolling, resume position, switch, search, version, blank book, comment, reopen");
        closed = true; Close();
    }
}

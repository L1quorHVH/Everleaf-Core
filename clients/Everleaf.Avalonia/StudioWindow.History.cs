using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private async Task CompareChapter(ManuscriptVersion version)
    {
        var doc = book.Id;
        var chapter = Current.ChapterId;
        var history = Ok(await core.ReadVersionAsync(doc, version.Id));
        var previous = history.Blocks.FirstOrDefault(x => x.Id == chapter && x.Kind == BlockKind.Chapter);
        var old = history.Blocks.Where(x => x.ParentId == chapter && x.Kind.IsWritingBlock())
            .OrderBy(x => x.Order, StringComparer.Ordinal).ToArray();
        var before = string.Join("\n", old.Select(x => x.Body.Plain));
        var changes = Ok(await core.CompareVersionAsync(doc, version.Id))
            .Where(c => c.Before?.ParentId == chapter || c.After?.ParentId == chapter).ToArray();
        int added = changes.Count(c => c.Before == null);
        int removed = changes.Count(c => c.After == null);
        var description = previous == null ? "保存此版本时还没有本章。" :
            $"与旧稿相比，当前稿新增 {added} 段，修改 {changes.Length - added - removed} 段，移除 {removed} 段。";
        var d = Dialog("本章版本对照", 930, 640);
        d.MinWidth = 600; d.MinHeight = 400;
        Control Column(string title, string? summary, string text, bool past)
        {
            var label = T(title, 16, past ? muted : accent, true);
            var body = new SelectableTextBlock
            {
                Text = text.Length == 0 ? "暂无正文" : text, FontSize = 17, LineHeight = 33, TextWrapping = TextWrapping.Wrap,
                Foreground = ink, FontFamily = serif
            };
            var content = Stack(14);
            if (!string.IsNullOrWhiteSpace(summary)) content.Children.Add(Wrap("摘要  ·  " + summary, 13, muted, 22));
            content.Children.Add(body);
            return Box(Rows("Auto,*", Row("*,Auto", label, T($"{WordCounter.Count(text).Words:N0} 字", 13, muted)),
                Scroll(Box(content, pad: new(0, 14, 0, 0)))), past ? rail : side, new(18), 10);
        }
        var copy = Primary("恢复为新章节", () => d.Close(true));
        copy.IsEnabled = previous != null && !shelf.IsReadOnly;
        var header = Stack(7, T(version.Label, 22, ink, true, serif),
            T($"{DateTimeOffset.FromUnixTimeMilliseconds(version.CreatedAt).ToLocalTime():yyyy-MM-dd HH:mm}    ·    {description}", 13, muted));
        var columns = Layout("*,12,*", "*", Column("旧稿  ·  " + previous?.Body.Plain, previous?.Summary, before, true), Box(),
            Column("当前  ·  " + Current.Metadata.Title, Current.Metadata.Summary, Current.View.Text, false));
        d.Content = Box(Rows("Auto,*,Auto", header, Box(columns, pad: new(0, 18)),
            Row("*,Auto,Auto", Wrap("副本放在同卷末尾，保留原章。", 13, muted, 21), B(T("关闭"), () => d.Close()), copy)), paper, new(22));
        if (!await d.ShowDialog<bool>(this) || previous == null) return;
        var title = await Ask("恢复为新章节", previous.Body.Plain + "（恢复稿）");
        if (title == null) return;
        var recovered = Ok(await core.CopyVersionChapterAsync(Current.Token, version.Id, title));
        foreach (var (from, to) in recovered.CommentIds)
            CopyHint(from, to);
        pendingBackup = true;
        await OpenBook(doc, recovered.ChapterId);
        Notice("已打开恢复稿，原章节保留。");
    }

    private void AddParagraphRemoval(ContextMenu menu, bool enabled)
    {
        var command = new MenuItem { Header = "删除当前段落", IsEnabled = enabled };
        var token = Current.Token;
        var caret = editor.CaretIndex;
        command.Click += (_, _) => Dispatcher.UIThread.Post(() => Run(async () =>
        {
            if (showingShelf || Current.Token != token || editor.CaretIndex != caret) return;
            if (!await ConfirmAction(this, "删除当前段落？", "本段正文和批注将移入「版本 → 段落回收站」。", "删除段落")) return;
            Ok(await core.FlushAsync());
            Command(new DeleteParagraph(caret, caret));
            Ok(await core.FlushAsync());
            Notice("段落已移入回收站", () => { Command(new UndoEdit()); return Task.CompletedTask; });
        }));
        menu.Items.Add(command);
    }

    private void ParagraphTrash() => Run(async () =>
    {
        var doc = book.Id;
        var items = Ok(await core.ReadTrashAsync(doc));
        var d = Dialog("段落回收站", 620, 520);
        var list = Stack(6);
        if (items.IsEmpty) list.Children.Add(Wrap("这部作品还没有已移除的段落。", 14, muted));
        foreach (var item in items)
        {
            var line = Wrap(item.Text.Length == 0 ? "空段落" : item.Text, 15, ink, 24);
            line.MaxLines = 3;
            var info = T($"{item.Location}    ·    {DateTimeOffset.FromUnixTimeMilliseconds(item.DeletedAt).ToLocalTime():yyyy-MM-dd HH:mm}", 13, muted);
            var restore = B(T("恢复", 14, accent, true), () => d.Close(item), "恢复段落");
            restore.IsEnabled = !shelf.IsReadOnly && item.ChapterId != null;
            list.Children.Add(Edge(Row("*,Auto", Stack(5, info, line), restore), rule, new(0, 0, 0, 1), pad: new(0, 12)));
        }
        d.Content = Box(Rows("Auto,Auto,*", T("段落回收站", 22, ink, true), Wrap("恢复后会打开该段原本所在的章节。", 14, muted), Scroll(list)), paper, new(24));
        if (await d.ShowDialog<TrashEntry?>(this) is not { } entry) return;
        var restored = Ok(await core.RestoreBlockAsync(doc, entry.Id, entry.Sequence));
        pendingBackup = true;
        await OpenBook(doc, restored.ParentId);
        int start = 0;
        foreach (var paragraph in Current.Content.Paragraphs)
        {
            if (paragraph.Id == restored.Id) { Locate(start, start + paragraph.Text.Length); break; }
            start += paragraph.Text.Length + 1;
        }
        Notice("段落已恢复。");
    });
}

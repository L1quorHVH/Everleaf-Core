using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private async Task<bool> ConfirmRemoval(string kind, string name, string message)
    {
        var d = Dialog("删除" + kind, 480, 282);
        d.MinHeight = 245;
        var cancel = B(T("取消"), () => d.Close());
        var confirm = Primary("移入回收站", () => d.Close(true));
        confirm.Background = Brush(prefs.Theme == "夜航" ? "#F59C91" : "#AE453C");
        var actions = Line(12, cancel, confirm);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var label = Wrap(name, 17, ink, 25);
        label.MaxLines = 2;
        d.Content = Box(Rows("Auto,*,Auto", T("删除" + kind + "？", 21, ink, true),
            Scroll(Box(Stack(10, label, Wrap(message, 14, muted, 23)), pad: new(0, 12))), actions), paper, new(24));
        d.Opened += (_, _) => cancel.Focus();
        return await d.ShowDialog<bool>(this);
    }

    private void DeleteBook(ShelfBook item) => Run(async () =>
    {
        if (!await ConfirmRemoval("作品", $"《{item.Title}》",
                $"全部 {item.ChapterCount} 章将随作品移入回收站。可以在书架上恢复整部作品。")) return;
        Ok(await core.DeleteBookAsync(item.Id));
        if (book?.Id == item.Id)
        {
            book = null!; chapters = [];
            prefs.LastBook = null;
        }
        shelf = shelf with { Books = shelf.Books.Remove(item) };
        ShowShelf();
        prefs.Save(prefPath);
        Notice("作品已移入书架回收站");
    });

    private static string KindLabel(BlockKind kind) => kind switch
    {
        BlockKind.Document => "作品",
        BlockKind.Volume => "卷",
        _ => "章节"
    };

    private void DeleteEntry(OutlineEntry entry) => Run(async () =>
    {
        var doc = book.Id;
        var original = Current.ChapterId;
        var volume = entry.Kind == BlockKind.Volume;
        var kind = KindLabel(entry.Kind);
        bool Includes(OutlineEntry c) => volume ? c.VolumeId == entry.Id : c.Id == entry.Id;
        var count = chapters.Count(Includes);
        bool current = Includes(chapters[Index]);
        var name = EntryTitle(entry);
        var detail = volume ? $"本卷和其中的 {count} 个章节将一起移入书架回收站。" : "本章的正文、章纲和批注将一起移入书架回收站。";
        if (count == chapters.Length) detail += "作品将保留一章新的空白稿。";
        if (!await ConfirmRemoval(kind, $"《{book.Title}》  ·  {name}", detail)) return;
        Ok(await core.FlushAsync());
        var latest = Ok(await core.ReadOutlineAsync(doc)).Entries.Single(x => x.Id == entry.Id);
        if (latest.Title != name || (entry.Id != original && latest.Sequence != entry.Sequence))
            throw new InvalidOperationException("目录已变化，请重新打开作品。");
        var next = !current ? original : chapters.Skip(Index + 1).FirstOrDefault(c => !Includes(c))?.Id
            ?? chapters.Take(Index).LastOrDefault(c => !Includes(c))?.Id;
        RememberPosition();
        if (volume) Ok(await core.DeleteVolumeAsync(doc, entry.Id, latest.Sequence));
        else Ok(await core.DeleteChapterAsync(doc, entry.Id, latest.Sequence));
        if (current)
        {
            showingShelf = true;
            shell.IsVisible = false;
            book = null!; chapters = [];
            prefs.Chapters.Remove(doc);
            try { await OpenBook(doc, next); }
            catch
            {
                if (showingShelf) await ToShelf();
                throw;
            }
        }
        else
        {
            folded.Remove(entry.Id);
            await RefreshOutline();
            today = Ok(await core.ReadProgressAsync(doc, DateOnly.FromDateTime(DateTime.Today))).TodayNet;
            baseCount = Words();
        }
        var deleted = Ok(await core.ReadLibraryTrashAsync()).Single(i => i.DocumentId == doc && i.EntryId == entry.Id);
        Notice(kind + "已移入回收站", async () =>
        {
            Ok(await core.RestoreLibraryItemAsync(deleted));
            await OpenBook(doc, original);
            Notice(kind + "已恢复");
        });
    });

    private void LibraryTrash() => Run(async () =>
    {
        var items = Ok(await core.ReadLibraryTrashAsync());
        var d = Dialog("回收站", 615, 490);
        var list = Stack(6);
        if (items.IsEmpty) list.Children.Add(Box(Wrap("回收站是空的。删除的作品和章节会显示在这里。", 15, muted), pad: new(0, 22)));
        foreach (var item in items)
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(item.DeletedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            var info = item.EntryId == null ? "作品" : $"{KindLabel(item.Kind)}  ·  《{item.BookTitle}》";
            var label = Stack(6, T(item.EntryTitle ?? item.BookTitle, 16, ink, true), T($"{info}  ·  {time}", 13, muted));
            var restore = B(T("恢复", 14, accent, true), () => d.Close(item), "恢复" + KindLabel(item.Kind));
            restore.IsEnabled = !shelf.IsReadOnly;
            list.Children.Add(Edge(Row("*,Auto", label, restore), rule, new(0, 0, 0, 1), pad: new(0, 12)));
        }
        d.Content = Box(Rows("Auto,*,Auto", T("回收站", 23, ink, true, serif), Scroll(list),
            Box(Wrap("先恢复作品或卷，再恢复之前单独删除的章节。", 13, muted, 21), pad: new(0, 14, 0, 0))), paper, new(24));
        if (await d.ShowDialog<LibraryTrashItem?>(this) is not { } selected) return;
        Ok(await core.RestoreLibraryItemAsync(selected));
        shelf = Ok(await core.ReadShelfAsync());
        if (book?.Id == selected.DocumentId)
        {
            book = Ok(await core.ReadOutlineAsync(book.Id));
            chapters = ReadingOrder(book);
        }
        ShowShelf();
        Notice(KindLabel(selected.Kind) + "已恢复");
    });
}

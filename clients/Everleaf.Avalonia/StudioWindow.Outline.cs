using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Everleaf.Application;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private void AttachOutlineMenu(Button row, OutlineEntry entry)
    {
        // Build the commands only when this row is used, not once per chapter on every navigation.
        var menu = new ContextMenu { FontFamily = ui, MinWidth = 208 };
        row.Tag = entry;
        row.ContextMenu = menu;
        menu.Opening += (_, args) =>
        {
            if (busy || closing || showingShelf || Composing) { args.Cancel = true; return; }
            var doc = book.Id;
            bool volume = entry.Kind == BlockKind.Volume;
            bool active = Current.ChapterId == entry.Id;
            bool writable = !shelf.IsReadOnly && (!active || !Current.IsReadOnly);
            var parent = volume ? entry.Id : entry.VolumeId;
            menu.Items.Clear();
            void Add(string label, string icon, Action action, bool enabled = true)
            {
                var command = new MenuItem { Header = label, Icon = Glyph(icon, size: 16), IsEnabled = enabled };
                command.Click += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (!showingShelf && book.Id == doc && !busy && !closing) action();
                });
                menu.Items.Add(command);
            }
            Add("新建章节", "plus", () => NewChapter(parent), !shelf.IsReadOnly);
            Add("新建卷", "folder", NewVolume, !shelf.IsReadOnly);
            menu.Items.Add(new Avalonia.Controls.Separator());
            Add(volume ? "重命名卷" : "重命名章节", "edit", () => EditEntry(entry, OutlineAction.Rename), writable);
            if (!volume)
            {
                Add("复制章节", "plus", () => Clone(entry), writable);
                Add("移动章节", "folder", () => MoveDialog(entry), writable);
                if (active)
                {
                    Add("从光标处分章", "edit", SplitHere, writable);
                    Add("合并下一章", "book", MergeFollowing, writable && Index + 1 < chapters.Length && chapters[Index + 1].VolumeId == entry.VolumeId);
                    Add("章节状态", "done", ChapterState, writable);
                }
                var summary = active ? Current.Metadata.Summary : entry.Summary;
                Add(string.IsNullOrEmpty(summary) ? "添加摘要" : "编辑摘要", "summary",
                    () => EditEntry(entry, OutlineAction.Summary), writable);
                Add("添加情节点", "beats", () => EditEntry(entry, OutlineAction.Beat), writable);
            }
            menu.Items.Add(new Avalonia.Controls.Separator());
            Add("在资源管理器中显示稿库", "folder", RevealLibrary);
            menu.Items.Add(new Avalonia.Controls.Separator());
            Add(volume ? "删除卷" : "删除章节", "trash", () => DeleteEntry(entry), writable);
        };
    }

    private void RevealLibrary() => Run(async () =>
    {
        Ok(await core.FlushAsync());
        var file = Path.Combine(folder, "data.db");
        if (OperatingSystem.IsWindows())
        {
            var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe")) { UseShellExecute = false };
            explorer.ArgumentList.Add("/select,");
            explorer.ArgumentList.Add(file);
            using var process = Process.Start(explorer);
        }
        else
        {
            using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        Notice("本书架的卷和章节共同保存在 data.db 中。");
    });

    private void NewChapter(string? volume) => Run(async () =>
    {
        if (await Ask("新建章节") is not { } name) return;
        var next = Ok(await core.CreateChapterAsync(book.Id, name, volume)).Editor!;
        await OpenBook(book.Id, next.ChapterId);
    });

    private void NewVolume() => Run(async () =>
    {
        if (await Ask("新建卷") is not { } name) return;
        var volume = Ok(await core.CreateVolumeAsync(book.Id, name));
        folded.Remove(volume.Id);
        await RefreshOutline(volume.Id);
        Notice("已新建卷，右键卷名即可添加章节");
    });

    private async Task RefreshOutline(string? reveal = null)
    {
        book = Ok(await core.ReadOutlineAsync(book.Id));
        chapters = ReadingOrder(book);
        Navigation(reveal);
        Header();
        ChapterTitle();
    }

    private enum OutlineAction { Rename, Summary, Beat }

    private void EditEntry(OutlineEntry entry, OutlineAction action) => Run(async () =>
    {
        var active = entry.Id == Current.ChapterId;
        var meta = active ? Current.Metadata : new ChapterMetadata(entry.Title, entry.Summary, entry.Beats);
        var prompt = action switch
        {
            OutlineAction.Rename => entry.Kind == BlockKind.Volume ? "重命名卷" : "重命名章节",
            OutlineAction.Summary => string.IsNullOrEmpty(meta.Summary) ? "添加摘要" : "编辑摘要",
            _ => "添加情节点"
        };
        var initial = action == OutlineAction.Rename ? meta.Title : action == OutlineAction.Summary ? meta.Summary ?? "" : "";
        if (await Ask(prompt, initial, action != OutlineAction.Rename, action == OutlineAction.Summary) is not { } value) return;
        var updated = action switch
        {
            OutlineAction.Rename => meta with { Title = value },
            OutlineAction.Summary => meta with { Summary = value.Length == 0 ? null : value },
            _ => meta with { Beats = meta.Beats.Add(value) }
        };
        if (active)
        {
            Update(updated);
            if (action != OutlineAction.Rename) Panel(0);
            return;
        }
        Ok(await core.EditOutlineAsync(book.Id, entry.Id, entry.Sequence, updated));
        await RefreshOutline(entry.Id);
        if (action != OutlineAction.Rename) Notice($"已更新《{entry.Title}》的章纲");
    });
}

using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Everleaf.Application;
using Everleaf.Application.Export;
using Everleaf.Core.Domain;
using Everleaf.Core.Export;
using Everleaf.Core.Storage;
using Everleaf.Export.Docx;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private static readonly ExportCatalog Formats = new([new TextManuscriptExporter(), new DocxManuscriptExporter()]);
    private static string WarningLabel(ExportLossKind kind) => kind switch
    {
        ExportLossKind.AuthorNotes => "作者备注",
        ExportLossKind.OutlineMetadata => "摘要与情节点",
        ExportLossKind.CharacterFormatting => "文字样式",
        ExportLossKind.ParagraphLayout => "段落排版",
        ExportLossKind.Comments => "批注",
        ExportLossKind.RubyReading => "注音",
        _ => "不兼容字符"
    };

    private void ExportBook() => Run(ShowBookExport);
    private async Task ShowBookExport()
    {
        Ok(await core.FlushAsync());
        var outline = Ok(await core.ReadOutlineAsync(book.Id));
        var all = ReadingOrder(outline);
        var d = Dialog("导出作品", 640, 660);
        d.MinWidth = 455; d.MinHeight = 410;
        var format = Options(["TXT 纯文本", "DOCX 文档"]);
        var styles = Options(StylePack.Presets.Select(p => p.Name));
        var volumes = outline.Entries.Where(e => e.Kind == BlockKind.Volume).ToArray();
        var scope = Options(new[] { "整部作品", "当前章节", "自选章节", "未分卷章节" }.Concat(volumes.Select(v => "分卷 · " + v.Title)));
        var template = new TextBox { Text = "{title}", MaxLength = 150 };
        var list = Stack(4);
        var choices = all.Select(c => new CheckBox { Content = T(c.Title), IsChecked = c.Id == Current.ChapterId }).ToArray();
        foreach (var item in choices) list.Children.Add(item);
        var summary = Wrap("", 14, accent, 22);
        var exampleTitle = Wrap("", 13, muted, 20);
        var styleRow = Row("82,*", T("排版预设"), styles);
        var scroll = list;
        var error = Wrap("", 13, muted, 20);
        string[] Selected() => all.Where((c, i) => scope.SelectedIndex switch
        {
            0 => true, 1 => c.Id == Current.ChapterId, 2 => choices[i].IsChecked == true,
            3 => c.VolumeId == null, >= 4 => c.VolumeId == volumes[scope.SelectedIndex - 4].Id, _ => false
        }).Select(c => c.Id).ToArray();
        void Refresh()
        {
            styleRow.IsVisible = format.SelectedIndex == 1;
            scroll.IsVisible = scope.SelectedIndex == 2;
            var ids = Selected();
            summary.Text = $"已选 {ids.Length} / {all.Length} 章，按目录顺序导出";
            var first = all.FirstOrDefault(c => c.Id == ids.FirstOrDefault());
            exampleTitle.Text = first == null ? "" : "首章预览　" + template.Text?.Replace("{n}", "1").Replace("{title}", first.Title);
        }
        foreach (var choice in choices) choice.IsCheckedChanged += (_, _) => Refresh();
        format.SelectionChanged += (_, _) => Refresh();
        template.TextChanged += (_, _) => Refresh();
        scope.SelectionChanged += (_, _) => Refresh();
        Refresh();
        var fields = Stack(13, T("导出作品", 23, ink, true, serif), T(book.Title, 16, muted),
            Row("82,*", T("文件格式"), format), styleRow, Row("82,*", T("导出范围"), scope),
            Row("82,*", T("章节标题"), template), Wrap("{title} 使用原章名，{n} 从 1 连续编号。仅影响导出文件。", 13, muted, 20), exampleTitle, summary);
        d.Content = Box(Rows("*,Auto", Scroll(Stack(10, fields, scroll)), Stack(8, error, Actions(d, "检查并导出", () =>
        {
            if (Selected().Length == 0) { error.Text = "请至少选择一章。"; return; }
            if (template.Text?.Contains("{title}") != true && template.Text?.Contains("{n}") != true)
            { error.Text = "模板中需要包含 {title} 或 {n}。"; return; }
            d.Close(true);
        }))), paper, new(24));
        if (!await d.ShowDialog<bool>(this)) return;
        bool word = format.SelectedIndex == 1;
        var selected = Selected();
        var pattern = template.Text!;
        var options = word ? ImmutableDictionary<string, string>.Empty.Add("style", StylePack.Presets[Math.Max(0, styles.SelectedIndex)].Name)
            : ImmutableDictionary<string, string>.Empty;
        var snapshot = Ok(await core.PrepareBookExportAsync(book.Id, Current.ChapterId));
        var plan = await Task.Run(() => Ok(Formats.Prepare(BookSelection.SelectChapters(snapshot, selected, pattern),
            new ExportRequest(word ? "everleaf.docx" : "everleaf.txt") { Options = options })));
        var loss = string.Join("、", plan.Warnings.Select(w => WarningLabel(w.Kind)).Distinct());
        if (loss.Length != 0 && !await ConfirmAction(this, "确认导出内容",
            $"将导出 {selected.Length} 章。以下内容会被省略或简化，原稿保留。\n\n{loss}\n\n需要保留历史和批注时，请另做整库备份。", "继续导出")) return;
        var destination = await PickDestination(book.Title, plan.Format.Extension);
        if (destination == null) return;
        await WriteExportFile(destination, plan.Format.Extension, async stream => { Ok(await plan.WriteAsync(stream)); });
        Notice($"已导出 {selected.Length} 章。");
    }

    private async Task<string?> PickDestination(string title, string extension)
    {
        var safe = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "选择导出位置", SuggestedFileName = safe + extension, DefaultExtension = extension[1..],
            FileTypeChoices = [new FilePickerFileType(extension[1..].ToUpperInvariant()) { Patterns = ["*" + extension] }]
        });
        return file == null ? null : file.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
    }

    internal static async Task WriteExportFile(string path, string extension, Func<Stream, Task> write)
    {
        if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择扩展名为 " + extension + " 的文件。");
        var temp = Path.Combine(Path.GetDirectoryName(path)!, ".everleaf-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await write(stream);
                await stream.FlushAsync();
            }
            // Never overwrite a backup with an open archive, even if a file picker allows it.
            File.Move(temp, path, overwrite: extension != ".zip");
        }
        finally { File.Delete(temp); }
    }

    private async Task ArchiveLibrary()
    {
        if (!await ConfirmAction(this, "导出整库开放归档",
            "ZIP 包含当前书架的作品、正文、历史、批注和回收站等私密内容。用于查阅和数据交换，不能用作整库恢复备份。请保存在安全位置并选择新文件名。", "选择位置")) return;
        var path = await PickDestination($"Everleaf-archive-{DateTime.Now:yyyyMMdd-HHmmss}", ".zip");
        if (path == null) return;
        await WriteExportFile(path, ".zip", async stream => { Ok(await core.ExportOpenArchiveAsync(stream)); });
        Notice("已导出整库开放归档。");
    }

    private async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = title });
        if (folders.Count == 0) return null;
        using var selected = folders[0];
        return selected.TryGetLocalPath() ?? throw new IOException("请选择本机目录。");
    }
    private async Task OpenMigration()
    {
        if (await PickFolder("选择已迁移的 Everleaf-WinUI 副本目录") is not { } dir) return;
        if (!File.Exists(Path.Combine(dir, "everleaf-migrated.txt")) || !File.Exists(Path.Combine(dir, "data.db")))
            throw new IOException("此目录不是已迁移的稿库副本。");
        new StudioWindow([], dir).Show();
    }
    private async Task MigrateLibrary()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "先退出 WinUI 旧版，再选择旧稿库 data.db",
            FileTypeFilter = [new FilePickerFileType("WinUI 稿库") { Patterns = ["*.db"] }]
        });
        if (files.Count == 0) return;
        using var source = files[0];
        var path = source.TryGetLocalPath() ?? throw new IOException("请选择本机上的旧库。");
        if (Path.GetFullPath(path).Equals(Path.Combine(folder, "data.db"), OperatingSystem.IsWindows() ?
                StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("请选择旧版稿库，当前稿库可直接备份。");
        Notice("正在检查旧版稿库…");
        using var preview = await Task.Run(() => WinUiMigration.Inspect(path));
        var books = preview.Shelf.Books;
        banner.IsVisible = false;
        if (!await ConfirmAction(this, "旧稿库检查通过",
            $"共 {books.Length} 部作品，{books.Sum(x => x.ChapterCount)} 章，{books.Sum(x => x.Words):N0} 字，{preview.AttachmentCount} 个附件。\n" +
            string.Join("、", books.Take(4).Select(x => x.Title)) +
            "\n\n将新建独立副本并在新窗口打开。保留原库和当前书架，旧版外观偏好不会迁移。", "选择副本位置")) return;
        if (await PickFolder("在旧稿库之外选择副本的上级目录") is not { } parent) return;
        var dir = await Task.Run(() => preview.SaveCopy(parent));
        new StudioWindow([], dir).Show();
        Notice("副本已保存，可在「设置 → 数据」重新打开。\n" + dir);
    }
}

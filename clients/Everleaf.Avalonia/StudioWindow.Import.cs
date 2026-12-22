using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Everleaf.Application;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private void ImportText() => Run(async () =>
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "导入文稿为新作品",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("文稿") { Patterns = ["*.txt", "*.md", "*.markdown", "*.docx"] }]
        });
        if (files.Count == 0) return;
        using var file = files[0];

        await using var stream = await file.OpenReadAsync();
        await PreviewImport(stream, file.Name);
    });

    internal async Task PreviewImport(Stream source, string filename)
    {
        if (source.CanSeek && source.Length > PlainTextImport.MaxBytes) throw new InvalidDataException("请选择不超过 16 MiB 的文稿。");
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int read;
        while ((read = await source.ReadAsync(chunk)) != 0)
        {
            if (buffer.Length + read > PlainTextImport.MaxBytes) throw new InvalidDataException("请选择不超过 16 MiB 的文稿。");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        var word = extension == ".docx";
        var markdown = extension is ".md" or ".markdown";
        var caption = word ? "导入 DOCX" : markdown ? "导入 Markdown" : "导入 TXT";
        var d = Dialog(caption, 650, 660);
        d.MinWidth = 460; d.MinHeight = 410;
        var title = new TextBox { FontFamily = ui, Text = Path.GetFileNameWithoutExtension(filename), PlaceholderText = "作品名称" };
        var names = new[] { "自动识别", "UTF-8", "GB18030 / GBK", "UTF-16 LE", "UTF-16 BE" };
        var encoding = new ComboBox { FontFamily = ui, ItemsSource = names, SelectedIndex = 0, Width = 164 };
        encoding.IsVisible = !word;
        var split = new CheckBox { Content = T(word ? "按一、二级标题分章" : markdown ? "按 # 和 ## 标题分章" : "自动识别章、回、节标题"), IsChecked = true };
        var summary = Wrap("", 14, accent, 22);
        var preview = Wrap("", 16, ink, 29);
        preview.FontFamily = serif;
        var scroll = Scroll(Box(preview, pad: new(17, 10)));
        PlainTextImport? plan = null;
        var import = Primary("导入为新作品", () => { if (plan != null) d.Close(true); });
        import.IsEnabled = false;
        int ticket = 0;
        void Enable() => import.IsEnabled = plan != null && !string.IsNullOrWhiteSpace(title.Text);
        async Task Refresh()
        {
            var current = ++ticket;
            plan = null; Enable(); summary.Text = "正在读取预览…"; preview.Text = "";
            if (encoding.SelectedIndex < 0) return;
            var code = (TextFileEncoding)encoding.SelectedIndex;
            var byChapter = split.IsChecked == true;
            try
            {
                var result = await Task.Run(() => ManuscriptImport.Parse(bytes, filename, code, byChapter));
                if (ticket != current) return;
                plan = result;
                summary.Text = $"{(word ? "Word" : names[(int)result.Encoding])}　·　{result.Characters:N0} 字符　·　{result.Chapters.Length:N0} 章";
                preview.Text = result.Preview;
                scroll.Offset = default;
                Enable();
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
            {
                if (ticket == current) summary.Text = ex.Message;
            }
        }
        title.TextChanged += (_, _) => Enable();
        encoding.SelectionChanged += async (_, _) => await Refresh();
        split.IsCheckedChanged += async (_, _) => await Refresh();
        d.Opened += async (_, _) => await Refresh();
        d.Closed += (_, _) => ++ticket;
        var top = Stack(12, T(caption, 23, ink, true, serif), T(filename, 13, muted),
            Row("Auto,*", T("作品名称　", 14, muted), title),
            Row("*,Auto", split, encoding), summary);
        var bottom = Stack(10, Wrap(word ? "按段落提取可见正文。图片、样式、批注、页眉页脚和表格布局不会导入。原文件保留。" :
            markdown ? "保留正文中的 Markdown 标记。不会下载图片或打开链接。导入会新建作品。" :
            "请检查预览是否有乱码。导入会新建作品，保留同名旧稿和原文件。", 13, muted, 21),
            Row("*,Auto", T("仅预览开头", 13, muted), Line(10, B(T("取消"), () => d.Close()), import)));
        d.Content = Box(Rows("Auto,*,Auto", Box(top, pad: new(0, 0, 0, 14)), Box(scroll, rail, radius: 9),
            Box(bottom, pad: new(0, 12, 0, 0))), paper, pad: new(24));
        if (!await d.ShowDialog<bool>(this) || plan == null) return;
        Notice("正在导入，请稍候…");
        var doc = Ok(await core.ImportBookAsync(title.Text!.Trim(), plan.Chapters));
        prefs.Covers[doc] = 1 + shelf.Books.Length % 4;
        try { await OpenBook(doc); }
        catch (Exception ex)
        {
            shelf = Ok(await core.ReadShelfAsync());
            ShowShelf();
            Notice("作品已导入，可从书架重新打开。" + ex.Message);
        }
    }
}

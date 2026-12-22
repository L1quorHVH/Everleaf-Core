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
    private Control Cover(string id, double w, double h)
    {
        int k = CoverIndex(id);
        var cover = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new(3, 7, 7, 3),
            ClipToBounds = true,
            BoxShadow = BoxShadows.Parse("0 3 8 0 #21172b24")
        };
        if (k == 0) cover.Child = new Image { Source = coast, Stretch = Stretch.UniformToFill };
        else
        {
            string[] colors = ["#dee3d5", "#edb287", "#243950", "#e8dfbe"];
            var panel = new Canvas { Width = 200, Height = 252, Background = Brush(colors[(k - 1) % 4]) };
            void Shape(string color, string data) => panel.Children.Add(new Avalonia.Controls.Shapes.Path { Fill = Brush(color), Data = Geometry.Parse(data) });
            switch ((k - 1) % 4)
            {
                case 0:
                    Shape("#879a88", "M0 154L63 87 97 137 143 70 200 140V260H0Z");
                    Shape("#405f57", "M0 116L73 151 112 127 200 177V260H0Z");
                    Shape("#213f3b", "M0 204L119 159 200 211V260H0Z"); break;
                case 1:
                    Shape("#b65635", "M53 260V143A51 51 0 0 1 155 143V260Z");
                    Shape("#f5d8a2", "M78 260V150A30 37 0 0 1 138 150V260Z");
                    Shape("#883f2d", "M38 245H170V260H38ZM52 231H156V245H52ZM67 217H142V231H67Z"); break;
                case 2:
                    Shape("#e8cb83", "M105 115A45 45 0 1 0 148 168A46 46 0 0 1 105 115Z M45 117L48 125 54 127 48 129 45 137 42 129 36 127 42 125Z");
                    panel.Children.Add(new Avalonia.Controls.Shapes.Path { Stroke = Brush("#b4bcca"), StrokeThickness = 1, Data = Geometry.Parse("M8 231A118 31 -38 1 1 192 85A118 31 -38 1 1 8 231") }); break;
                default:
                    Shape("#688367", "M68 260Q122 170 84 96Q130 163 99 191Q145 133 164 136Q166 173 99 192L93 211Q140 180 155 196Q148 224 87 218L74 260ZM97 183Q38 173 39 133Q75 133 97 183Z");
                    Shape("#d88062", "M66 100A18 18 0 1 0 102 100A18 18 0 1 0 66 100"); break;
            }
            cover.Child = new Viewbox { Child = panel, Stretch = Stretch.UniformToFill };
        }
        return cover;
    }
    private void ShowShelf()
    {
        showingShelf = true; shell.IsVisible = false; focus = false;
        if (shelfPage != null) surface.Children.Remove(shelfPage);
        var tools = Line(8, B(Line(7, Glyph("trash"), T("回收站")), LibraryTrash, "回收站"),
            B(Line(7, Glyph("settings"), T("设置")), Settings, "设置"));
        if (book != null) tools.Children.Add(B(Line(7, Glyph("book"), T("返回写作")), () => Run(() => OpenBook(book.Id))));
        var top = Row("*,Auto", Logo(), tools);
        top.VerticalAlignment = VerticalAlignment.Center;
        var grid = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var filter = new TextBox { Width = 210, PlaceholderText = "书名、作者或简介", FontFamily = ui, CornerRadius = new(8), BorderBrush = rule, Background = paper };
        var sort = Options(["最近修改", "按书名", "按字数", "按封面"], example ? 3 : 0);
        var series = Options(shelf.Series.Select(s => s.Name).Prepend("独立作品").Prepend("全部系列"));
        sort.Width = 118; series.Width = 132; sort.Margin = series.Margin = new(0, 0, 8, 0);
        void Tiles()
        {
            grid.Children.Clear();
            var ordered = shelf.Books.OrderByDescending(b => b.Pinned);
            var items = sort.SelectedIndex switch
            {
                1 => ordered.ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
                2 => ordered.ThenByDescending(b => b.Words),
                3 => ordered.ThenBy(b => CoverIndex(b.Id)),
                _ => ordered.ThenByDescending(b => b.UpdatedAt)
            };
            foreach (var b in items)
            {
                if (series.SelectedIndex == 1 && b.SeriesId != null ||
                    series.SelectedIndex >= 2 && b.SeriesId != shelf.Series[series.SelectedIndex - 2].Id) continue;
                var query = filter.Text?.Trim() ?? "";
                if (!new[] { b.Title, b.Author, b.Description }.Any(x => x.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                int k = CoverIndex(b.Id);
                var title = Wrap(b.Title, 21, Brush(k == 3 ? "#f5e8c8" : "#253b34"), 32);
                title.FontFamily = serif; title.FontWeight = FontWeight.Bold; title.TextAlignment = TextAlignment.Center;
                title.Margin = new(12, k == 0 ? 20 : 28, 12, 0); title.MaxLines = 3; title.VerticalAlignment = VerticalAlignment.Top;
                var jacket = new Grid { Width = 192, Height = 242, Children = { Cover(b.Id, 192, 242), title } };
                var tile = B(Stack(6, jacket, Box(T((b.Pinned ? "★ " : "") + b.Title, 16, ink, true), pad: new(0, 8, 64, 0)), Box(T($"{b.ChapterCount} 章 · {b.Words:N0} 字  {b.Author}", 13, muted), pad: new(0, 0, 64, 0))),
                    () => Run(() => OpenBook(b.Id)), b.Title);
                tile.Padding = new(0); tile.Width = 192;
                var remove = I("trash", "删除作品", () => DeleteBook(b));
                remove.IsEnabled = !shelf.IsReadOnly;
                remove.HorizontalAlignment = HorizontalAlignment.Right;
                remove.VerticalAlignment = VerticalAlignment.Bottom;
                remove.Background = side;
                remove.Margin = new(0, 0, 0, 7);
                ToolTip.SetTip(remove, "删除作品 · " + b.Title);
                var edit = I("edit", "作品资料", () => BookInfo(b));
                edit.IsEnabled = !shelf.IsReadOnly; edit.Background = side;
                edit.HorizontalAlignment = HorizontalAlignment.Right; edit.VerticalAlignment = VerticalAlignment.Bottom;
                edit.Margin = new(0, 0, 33, 7);
                ToolTip.SetTip(edit, "作品资料 · " + b.Title);
                if (b.Description.Length > 0) ToolTip.SetTip(tile, b.Description);
                grid.Children.Add(new Grid { Width = 192, Margin = new(0, 0, 26, 28), Children = { tile, edit, remove } });
            }
            if (grid.Children.Count == 0) grid.Children.Add(T(shelf.Books.IsEmpty ? "书架还是空的，创建第一部作品开始写作。" : "没有匹配的作品", 15, muted));
        }
        sort.SelectionChanged += (_, _) => Tiles(); series.SelectionChanged += (_, _) => Tiles();
        filter.TextChanged += (_, _) => Tiles(); Tiles();
        var actions = Line(10, B(Line(7, Glyph("import", accent), T("导入文稿", 14, accent)), ImportText, "导入 TXT、Markdown 或 DOCX"),
            Primary("＋  新建作品", NewBook));
        var page = Stack(24, Row("*,Auto", T("我的书架", 30, ink, true, serif), actions));
        if (book != null)
        {
            var hero = new Grid { Height = 244 };
            var isCoast = CoverIndex(book.Id) == 0;
            if (isCoast)
            {
                var img = new Image { Source = coast, Stretch = Stretch.UniformToFill, OpacityMask = Fade(true), VerticalAlignment = VerticalAlignment.Center };
                var crop = new Border { ClipToBounds = true, Child = img };
                crop.SizeChanged += (_, _) => { var h = Math.Max(244, crop.Bounds.Width); img.Height = h; img.Margin = new(0, -(h - 244) * .33, 0, -(h - 244) * .67); };
                hero.Children.Add(Row("29*,71*", new Border(), crop));
            }
            var fg = isCoast ? Brush("#193d34") : ink;
            var resume = Stack(10, T("上 次 写 到", 13, fg), T(book.Title, 34, fg, true, serif), T(Current.Metadata.Title, 15, fg),
                Box(Primary("继续写作　→", () => Run(() => OpenBook(book.Id))), pad: new(0, 14, 0, 0)));
            resume.Children[^1].HorizontalAlignment = HorizontalAlignment.Left;
            resume.VerticalAlignment = VerticalAlignment.Center; resume.Margin = new(48, 0, 20, 0);
            hero.Children.Add(resume);
            var frame = Box(hero, isCoast ? Brush("#f6e6ce") : active, radius: 15); frame.ClipToBounds = true; page.Children.Add(frame);
        }
        page.Children.Add(Row("Auto,*", Line(5, T("全部作品", 18, ink, true), T(shelf.Books.Length + " 本　", 13, muted)), new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { series, sort, filter } }));
        grid.Margin = new(0, 0, -26, 0); page.Children.Add(grid);
        page.MaxWidth = 1080; page.Margin = new(40, 42);
        var bottom = Row("*,Auto", T(ShelfName + " · 独立保存", 13, muted),
            B(T(example ? "打开我的书架" : "浏览示例书架", 14, accent), OpenOtherLibrary));
        page.Children.Add(bottom);
        shelfPage = Box(Rows("64,*", Edge(top, rule, new(0, 0, 0, 1), paper, new(24, 0)), Scroll(page)), side);
        surface.Children.Insert(1, shelfPage);
    }
    private void OpenOtherLibrary()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.Windows.OfType<StudioWindow>().FirstOrDefault(x => x.example != example && !x.Migrated && x.capture == null) is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var w = new StudioWindow(example ? [] : ["--demo"]);
        w.Show();
    }
}

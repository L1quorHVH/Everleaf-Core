using System.Diagnostics;
using System.Numerics;
using Everleaf.Editor;
using Everleaf.Core.Domain;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Windows.Foundation;

// 无窗口的真实 Win2D / DirectWrite 检查；不以它替代中文输入法人工验收。
using var device = CanvasDevice.GetSharedDevice();
using var format = PaperTextFormat.Create(20);
var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}
using (var empty = new CanvasTextLayout(device, " ", format, 720, 0))
    Check(float.IsFinite(empty.GetCaretPosition(0, false).X), "空文档光标必须可定位");
using (var shortLayout = new CanvasTextLayout(device, "甲乙中文👩‍💻", format, 720, 0))
{
    var regions = shortLayout.GetCharacterRegions(2, 2);
    Check(regions.Length > 0 && regions[0].LayoutBounds.Width > 0, "选区必须有实际几何范围");
    var caret = shortLayout.GetCaretPosition(2, false);
    shortLayout.HitTest(new Vector2(caret.X + 1, caret.Y + 10), out var hit, out _);
    Check(hit.CharacterIndex == 2, "字符命中应与光标定位一致");
    Check(float.IsFinite(shortLayout.GetCaretPosition(9, false).X), "文末光标必须可定位");
    using var target = new CanvasRenderTarget(device, 800, 200, 96);
    using (var drawing = target.CreateDrawingSession())
    {
        drawing.Clear(Color.FromArgb(255, 255, 255, 255));
        drawing.DrawTextLayout(shortLayout, 20, 20, Color.FromArgb(255, 0, 0, 0));
    }
    Check(target.GetPixelBytes().Any(value => value != 255), "原生画布必须绘制出实际文字像素");
}

// 像素回归检查使用稿纸实际格式。只检查字形墨迹是否落在 Win2D 返回的选区内，
// 可以捕获基线错位，即使鼠标命中和选区尺寸各自看起来正常。
foreach (var (fontSize, dpi) in new[] { (15f, 96f), (19f, 144f), (32f, 144f), (20f, 192f) })
{
    const string sample = "甲乙gyp中文\n山水序章";
    using var paper = PaperTextFormat.Create(fontSize);
    using var layout = new CanvasTextLayout(device, sample, paper, 108, 0);
    var regions = layout.GetCharacterRegions(0, sample.Length).Select(region => region.LayoutBounds).ToArray();
    Check(regions.Select(region => region.Y).Distinct().Count() >= 2, "示例应覆盖多行选区");
    using var target = new CanvasRenderTarget(device, 220, 300, dpi);
    var origin = new Vector2(34.5f, 42.5f);
    using (var drawing = target.CreateDrawingSession())
    {
        drawing.Clear(Color.FromArgb(255, 255, 255, 255));
        drawing.DrawTextLayout(layout, origin.X, origin.Y, Color.FromArgb(255, 0, 0, 0));
    }
    var bytes = target.GetPixelBytes();
    var width = checked((int)target.SizeInPixels.Width);
    var scale = dpi / 96;
    var ink = 0;
    var outside = 0;
    for (var i = 0; i < bytes.Length; i += 4)
    {
        if (bytes[i] >= 80 || bytes[i + 1] >= 80 || bytes[i + 2] >= 80) continue;
        ink++;
        var x = (i / 4 % width + 0.5) / scale - origin.X;
        var y = (i / 4 / width + 0.5) / scale - origin.Y;
        // 字形的少量侧边溢出与设备像素取整是正常的。
        if (!regions.Any(rect => new Rect(rect.X - 2, rect.Y - 1, rect.Width + 4, rect.Height + 2).Contains(new Point(x, y))))
            outside++;
    }
    Check(ink > 0 && outside <= ink / 100, $"{fontSize} DIP / {dpi} DPI 的选区与字形错位：{outside}/{ink} 个墨迹像素在选区外");
}
var seed = "雨停以后，窗外的树叶仍在轻轻摇晃。她翻开笔记，写下故事的第一行。";
using (var paper = new PaperLayout())
{
    var first = new ChapterParagraph("a", "a0", "甲乙丙丁")
    {
        Marks = [new(0, 1, new StyleMark(TextStyle.Bold)), new(1, 2, new StyleMark(TextStyle.Dot)),
            new(2, 4, new RubyMark("bǐng dīng", true)), new(4, 4, new CommentMark("c", "批注"))]
    };
    var scene = new ChapterParagraph("b", "a1", "") { Kind = BlockKind.SceneBreak };
    var note = new ChapterParagraph("d", "a2", "作者备注") { Kind = BlockKind.Note };
    paper.Rebuild(device, [first, scene, note], 200, 19, lab: false);
    var (start, _) = paper.Caret(0);
    Check(start.X >= 30 && paper.Hit(0, start.Y + 8) == 0, "首行缩进不能进入正文坐标");
    var (sceneCaret, sceneHeight) = paper.Caret(5);
    Check(paper.Hit(95, sceneCaret.Y + sceneHeight / 2) == 5, "场景分隔的显示字符不进入可编辑范围");
    var (next, _) = paper.Caret(6);
    Check(next.Y > sceneCaret.Y && paper.Hit(next.X + 1, next.Y + 9) == 6, "场景分隔之后仍对齐章内偏移");
    var (rubyBase, _) = paper.Caret(2);
    using var target = new CanvasRenderTarget(device, 260, 210, 96);
    var accent = Color.FromArgb(255, 179, 60, 40);
    using (var drawing = target.CreateDrawingSession())
    {
        drawing.Clear(Color.FromArgb(255, 255, 255, 255));
        paper.Draw(drawing, 20, 20, 210, Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 90, 90, 90),
            accent, Color.FromArgb(128, 90, 150, 200), 1, 2, 0, 0);
    }
    var marker = target.GetPixelColors().Any(color => color.R == accent.R && color.G == accent.G && color.B == accent.B);
    Check(marker && rubyBase.X > start.X, "实际绘制应包含零宽批注标记与注音基字的位置");
}
const string mixed = "汉字𠮷 Latin 👩‍💻";
using (var layout = new CanvasTextLayout(device, mixed, format, 260, 0))
{
    Check(layout.GetCharacterRegions(2, "𠮷".Length).Any(region => region.LayoutBounds.Width > 0) &&
          layout.GetCaretPosition(4, false).X > layout.GetCaretPosition(2, false).X,
        "扩展汉字混排应提供可用的选区与光标几何");
    Check(layout.GetCharacterRegions(mixed.IndexOf("👩‍💻", StringComparison.Ordinal), "👩‍💻".Length)
        .Any(region => region.LayoutBounds.Width > 0), "表情组合字符应提供可用的选区范围");
}
foreach (var length in new[] { 5000, 20000 })
{
    var text = string.Concat(Enumerable.Repeat(seed, length / seed.Length + 1))[..length];
    var times = new List<double>();
    for (var i = 0; i < 11; i++)
    {
        var watch = Stopwatch.StartNew();
        using var layout = new CanvasTextLayout(device, text, format, 720, 0);
        // 读取几何信息确保触发真实排版，而不只是测对象构造。
        var bounds = layout.LayoutBounds;
        var end = layout.GetCaretPosition(text.Length, false);
        watch.Stop();
        Check(bounds.Height > 36 && end.Y > 0, $"{length} 字段落应真实换行排版");
        times.Add(watch.Elapsed.TotalMilliseconds);
    }
    var warm = times.Skip(1).Order().ToArray();
    Console.WriteLine($"{length} UTF-16 units / 720 DIP / 20 DIP font: first {times[0]:F2} ms; warm median {(warm[4] + warm[5]) / 2:F2} ms");
}
Console.WriteLine($"PASS: {checks} native layout checks");

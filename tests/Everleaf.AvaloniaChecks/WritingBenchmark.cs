using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Everleaf.Application;
using Everleaf.Hosting;
using Everleaf.Studio;

internal static class WritingBenchmark
{
    private static T Ok<T>(WorkspaceResult<T> r) => r.IsSuccess ? r.Value! : throw new InvalidOperationException(r.Error!.Diagnostic);

    public static async Task Run(int characters, bool reverse)
    {
        if (characters is < 1000 or > 50000 || characters % 100 != 0)
            throw new ArgumentException("请输入 1000 至 50000 之间的整百字符数。");
        var root = Directory.CreateTempSubdirectory("everleaf-perf-");
        try
        {
            var line = string.Concat(Enumerable.Repeat("沿着海岸线走到旧灯塔时，风已停了。", 10))[..100];
            var body = string.Join('\n', Enumerable.Repeat(line, characters / 100));
            await using (var core = Ok(await EverleafRuntime.OpenAsync(new(Path.Combine(root.FullName, "data.db")))))
            {
                var chapter = Ok(await core.CreateBookAsync("性能试写")).Editor!;
                var prefs = new Preferences { LastBook = chapter.DocumentId };
                prefs.Chapters[chapter.DocumentId] = chapter.ChapterId;
                prefs.Save(Path.Combine(root.FullName, "studio.json"));
                var snapshot = chapter;
                for (int n = 0; n < characters / 100; n++)
                {
                    int offset = n * 101;
                    if (n > 0) snapshot = Ok(core.Edit(snapshot.Token, new ReplaceText(offset - 1, offset - 1, "", true))).Editor!;
                    snapshot = Ok(core.Edit(snapshot.Token, new ReplaceText(offset, offset, line))).Editor!;
                }
                if (snapshot.Content.Paragraphs.Count != characters / 100) throw new Exception("分段不正确");
                foreach (int p in new[] { 10, characters / 200 * 101 + 10, body.Length - 20 })
                    snapshot = Ok(core.Edit(snapshot.Token, new AddComment(p, p + 3, "测试批注"))).Editor!;
                Ok(await core.FlushAsync());
            }
            Console.WriteLine($"chars={characters}, 3 comments, 10 warmups + 50 samples, {Environment.OSVersion}, {Environment.ProcessorCount} logical CPUs");
            string[] positions = ["start", "middle", "end"];
            if (reverse) Array.Reverse(positions);
            var window = new StudioWindow([], root.FullName);
            window.Show();
            try
            {
                TextBox? Editor() => window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Text == body);
                for (int i = 0; i < 200 && Editor() == null; ++i) await Task.Delay(30);
                var editor = Editor() ?? throw new Exception("未载入测试章节");
                var marks = window.GetVisualDescendants().OfType<ManuscriptLayer>().Single();
                foreach (var mode in new[] { "normal", "notes", "focus" })
                {
                    if (mode != "normal")
                    {
                        var button = window.GetVisualDescendants().OfType<Button>().Single(b =>
                            AutomationProperties.GetName(b) == (mode == "notes" ? "批注" : "Ctrl Shift F"));
                        var pos = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                        window.MouseMove(pos);
                        window.MouseDown(pos, MouseButton.Left);
                        window.MouseUp(pos, MouseButton.Left);
                        await Task.Delay(120);
                        if (mode == "notes" && window.GetVisualDescendants().OfType<Button>().Count(b =>
                            AutomationProperties.GetName(b) == "删除批注") != 3) throw new Exception("批注侧栏未打开");
                        if (mode == "focus" && marks.ZIndex <= 0) throw new Exception("未进入专注");
                    }
                    foreach (var position in positions)
                    {
                        editor.Focus();
                        var original = editor.Text!;
                        int start = position == "start" ? 0 : position == "middle" ? original.Length / 2 : original.Length;
                        editor.CaretIndex = start;
                        window.UpdateLayout();
                        await Task.Delay(100);
                        Measure(window, marks, mode, position);
                        if (editor.Text != original.Insert(start, new string('风', 60))) throw new Exception("输入位置或内容错误");
                        // Undo the inserts instead of replacing the document, so all three anchors survive.
                        for (int i = 0; i < 60 && editor.Text != original; ++i)
                        {
                            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
                            window.KeyReleaseQwerty(PhysicalKey.Z, RawInputModifiers.Control);
                        }
                        if (editor.Text != original) throw new Exception("未恢复基准正文");
                        window.UpdateLayout();
                    }
                }
            }
            finally
            {
                window.Close();
                for (int i = 0; i < 200 && window.IsVisible; ++i) await Task.Delay(30);
                if (window.IsVisible) throw new Exception("未能关闭性能测试窗口");
            }
        }
        finally { root.Delete(true); }
    }

    private static void Measure(StudioWindow window, ManuscriptLayer marks, string mode, string position)
    {
        List<double> input = [], overlay = [], bytes = [], overlayBytes = [];
        var presenter = window.GetVisualDescendants().OfType<ManuscriptPresenter>().Single();
        List<double> formatting = [];
        int passes = 0;
        double elapsed = 0;
        presenter.LayoutMeasured = duration => { elapsed += duration.TotalMilliseconds; passes++; };
        for (int n = 0; n < 60; n++)
        {
            elapsed = 0;
            if (n == 10) passes = 0;
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            window.KeyTextInput("风");
            window.UpdateLayout();
            long t1 = Stopwatch.GetTimestamp();
            long b1 = GC.GetAllocatedBytesForCurrentThread();
            using (var dc = new DrawingGroup().Open()) marks.Render(dc);
            long t2 = Stopwatch.GetTimestamp();
            long b2 = GC.GetAllocatedBytesForCurrentThread();
            if (n < 10) continue;
            formatting.Add(elapsed);
            input.Add(Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds);
            overlay.Add(Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds);
            bytes.Add((b1 - b0) / 1024d);
            overlayBytes.Add((b2 - b1) / 1024d);
        }
        presenter.LayoutMeasured = null;
        formatting.Sort();
        input.Sort(); overlay.Sort(); bytes.Sort(); overlayBytes.Sort();
        Console.WriteLine($"{mode}/{position}: input+layout median/p95 {input[24]:F2}/{input[47]:F2}ms {bytes[24]:F0}KiB; text layout {formatting[24]:F2}ms ({passes / 50d:F1} calls); overlay recording {overlay[24]:F3}/{overlay[47]:F3}ms {overlayBytes[24]:F1}KiB");
    }
}

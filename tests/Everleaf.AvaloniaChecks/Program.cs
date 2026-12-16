using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Everleaf.Studio;
using Everleaf.Core.Domain;
using Everleaf.Hosting;

Checks.BuildAvaloniaApp().SetupWithoutStarting();
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var run = Checks.Run();
_ = run.ContinueWith(_ => timeout.Cancel(), TaskScheduler.Default);
Avalonia.Threading.Dispatcher.UIThread.MainLoop(timeout.Token);
if (!run.IsCompletedSuccessfully)
{
    Console.Error.WriteLine(run.Exception?.ToString() ?? "UI check timeout");
    Environment.ExitCode = 1;
}

public static class Checks
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task<bool> Run()
    {
        var directory = Directory.CreateTempSubdirectory("everleaf-ui-");
        var window = new StudioWindow(["--demo"], directory.FullName);
        window.Show();
        try
        {
            TextBox? Editor() => window.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.Classes.Contains("manuscript") && t.Text?.Length > 100);
            for (int i = 0; i < 150 && Editor() == null; ++i) await Task.Delay(50);
            var editor = Editor() ?? throw new InvalidOperationException("示例未加载");
            await Task.Delay(150);
            window.UpdateLayout();
            var text = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            var initial = editor.Text!;
            Button[] Buttons(string label) => window.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == label).ToArray();
            async Task Click(Button button)
            {
                window.UpdateLayout();
                var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(p);
                window.MouseDown(p, MouseButton.Left);
                window.MouseUp(p, MouseButton.Left);
                await Task.Delay(75);
            }
            void Undo()
            {
                window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            }
            Point At(int index)
            {
                var rect = text.TextLayout.HitTestTextPosition(index);
                return text.TranslatePoint(new Point(rect.Left + 1, rect.Center.Y), window)!.Value;
            }
            async Task Drag(int start, int end)
            {
                var a = At(start);
                var b = At(end);
                window.MouseMove(a);
                window.MouseDown(a, MouseButton.Left);
                await Task.Delay(550);
                for (var step = 1; step <= 10; ++step)
                    window.MouseMove(a + (b - a) * (step / 10d), RawInputModifiers.LeftMouseButton);
                var during = editor.SelectedText;
                window.MouseUp(b, MouseButton.Left);
                await Task.Delay(80);
                var expected = initial[Math.Min(start, end)..Math.Max(start, end)];
                Console.WriteLine($"Drag {start} -> {end}  held={during?.Length}  released={editor.SelectedText?.Length}  focused={editor.IsFocused}  expected={expected.Length}");
                Require(during == expected && editor.SelectedText == expected && editor.IsFocused, "按住左键拖动及松开后应保留选区和键盘焦点");
            }
            await Drag(1, 8);
            Require(Buttons("添加批注 · Ctrl+M").Length == 1, "单段选区可添加批注");
            await Click(Buttons("添加批注 · Ctrl+M").Single());
            var dialog = window.OwnedWindows.OfType<Window>().Single();
            var field = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            field.Text = "由选区添加";
            var confirm = dialog.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content is TextBlock { Text: "确定" });
            var target = confirm.TranslatePoint(new Point(confirm.Bounds.Width / 2, confirm.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseMove(target);
            dialog.MouseDown(target, MouseButton.Left);
            dialog.MouseUp(target, MouseButton.Left);
            await Task.Delay(150);
            Require(Buttons("删除批注").Length == 3 && window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.IsEffectivelyVisible && t.Text == initial[1..8]), "底栏批注保留选中引文");
            Undo();
            await Click(Buttons("章纲").Single());
            await Drag(31, 17);
            await Drag(3, 34);
            Require(editor.Text == initial, "拖选不应更改正文");
            Require(Buttons("添加批注 · Ctrl+M").Length == 0, "跨段选区不显示单段批注按钮");
            await Drag(3, 9);
            window.KeyTextInput("替换");
            Require(editor.Text == initial[..3] + "替换" + initial[9..], "输入替换选中文字");
            Undo();
            Require(editor.Text == initial, "撤销选区替换");
            var beats = Buttons("编辑情节点").Select(b => ((TextBlock)b.Content!).Text!).ToArray();
            Require(beats.Length == 4, "样例含四条情节点");
            await Click(Buttons("删除情节点")[1]);
            Require(Buttons("删除情节点").Length == 3, "删除第二个情节点");
            await Click(Buttons("撤销删除").Single());
            Require(Buttons("删除情节点").Length == 4, "撤销删除情节点");
            await Click(Buttons("删除情节点")[1]);
            await Click(Buttons("批注").Single());
            await Click(Buttons("删除批注")[0]);
            Require(Buttons("删除批注").Length == 1 && editor.Text == initial, "删除批注不删除正文");
            Undo();
            await Task.Delay(60);
            Require(Buttons("删除批注").Length == 2, "Ctrl+Z 恢复批注");
            await Click(Buttons("删除批注")[0]);
            Require(Buttons("删除批注").Length == 1, "再次删除批注");
            window.Close();
            for (int i = 0; i < 100 && window.IsVisible; ++i) await Task.Delay(25);
            Require(!window.IsVisible, "窗口正常关闭");
            var prefs = Preferences.Load(Path.Combine(directory.FullName, "studio.json"));
            await using var core = (await EverleafRuntime.OpenAsync(new(Path.Combine(directory.FullName, "data.db")))).Value!;
            var doc = prefs.LastBook!;
            var restored = (await core.OpenChapterAsync(doc, prefs.Chapters[doc])).Value!.Editor!;
            Require(restored.Metadata.Beats.SequenceEqual(beats.Where((_, i) => i != 1)), "重开后情节点内容和顺序");
            var remaining = restored.Content.Paragraphs.SelectMany(p => p.Marks).Select(m => m.Mark).OfType<CommentMark>().Single();
            Require(restored.Content.Text == initial && remaining.Text.Contains("守塔人"), "重开后只保留另一条批注，正文不变");
            Console.WriteLine("PASS drag, replace, undo, delete beats and comments, reopen");
            return true;
        }
        finally
        {
            if (window.IsVisible) window.Close();
            for (int i = 0; i < 100 && window.IsVisible; ++i) await Task.Delay(25);
            if (!window.IsVisible) directory.Delete(true);
        }
    }
}

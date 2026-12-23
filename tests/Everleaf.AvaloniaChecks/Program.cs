using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Everleaf.Studio;
using Everleaf.Core.Domain;
using Everleaf.Hosting;

Checks.BuildAvaloniaApp().SetupWithoutStarting();
bool perf = args is ["--perf", _] or ["--perf", _, "--reverse"];
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(perf ? 600 : 100));
Task run = perf ? WritingBenchmark.Run(int.Parse(args[1]), args.Length == 3) : Checks.Run();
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
            var duplicate = new StudioWindow(["--demo"], directory.FullName);
            duplicate.Show();
            for (int i = 0; i < 120 && duplicate.IsVisible; i++) await Task.Delay(30);
            Require(!duplicate.IsVisible && window.IsVisible, "重复启动回到已有窗口");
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
            async Task DialogClick(Window dialog, string label)
            {
                dialog.UpdateLayout();
                var button = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Content is TextBlock t && t.Text == label);
                var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), dialog)!.Value;
                dialog.MouseMove(p);
                dialog.MouseDown(p, MouseButton.Left);
                dialog.MouseUp(p, MouseButton.Left);
                await Task.Delay(100);
            }
            async Task CreativeClick(string name)
            {
                for (int i=0; i<80 && !Buttons(name).Any(); i++) await Task.Delay(30);
                await Click(Buttons(name).First());
                await Task.Delay(100);
            }
            async Task Preview(string name)
            {
                if (Environment.GetEnvironmentVariable("EVERLEAF_PREVIEW") is not {} dest) return;
                Directory.CreateDirectory(dest);
                await Task.Delay(150);
                window.UpdateLayout();
                var surface=(Control)window.Content!;
                using var bitmap=new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)surface.Bounds.Width,(int)surface.Bounds.Height));
                bitmap.Render(surface);
                bitmap.Save(Path.Combine(dest,name+".png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            editor.SelectionStart=1;editor.SelectionEnd=8;
            await CreativeClick("创作空间");
            await Preview("people");
            await CreativeClick("伏笔追踪");
            await Preview("clue");
            await CreativeClick("返回写作");
            Require(editor.SelectedText==initial[1..8],"普通返回保留选区");
            await CreativeClick("创作空间");
            await CreativeClick("伏笔追踪");
            await CreativeClick("定位原文");
            Require(editor.SelectedText=="邮戳上的日期是明天","引用定位");
            await CreativeClick("返回资料");
            await CreativeClick("返回写作");
            // A deterministic fixture confined to this test's private, disposable database.
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(directory.FullName,"data.db")};Pooling=False"))
            {
                db.Open();
                using var seed = db.CreateCommand();
                seed.CommandText = """
                    WITH RECURSIVE days(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM days WHERE n<364)
                    INSERT OR REPLACE INTO daily_stats(doc_id,date,start_count,end_count,updated_at)
                    SELECT id,date($today, '-'||n||' days'),500,500+CASE WHEN n=1 THEN -200
                        WHEN n%17=0 THEN 0 WHEN n%23=0 THEN -100 ELSE (n*271+n*n*59)%2650 END,0
                    FROM docs,days WHERE title='雾港来信' AND (n*29+n*n*13)%37<26 OR title='雾港来信' AND n=1
                    """;
                seed.Parameters.AddWithValue("$today", DateTime.Today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
                seed.ExecuteNonQuery();
            }
            await CreativeClick("写作统计");
            await CreativeClick("前一天");
            bool HasText(string value) => window.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsEffectivelyVisible && t.Text==value);
            Require(HasText("净增 -200 字") && !HasText("净减"), "关闭净减时保留真实明细并隐藏图例");
            await Preview("heat");
            var loss=window.GetVisualDescendants().OfType<ToggleSwitch>().Single(t=>t.IsEffectivelyVisible);
            Require(loss.IsChecked==false,"净减默认隐藏");
            await CreativeClick("柱状图");
            Require(HasText("净增 -200 字") && !HasText("净减"),"柱状图关闭净减");
            await Preview("bars-hidden");
            await CreativeClick("热力图");
            await Click(window.GetVisualDescendants().OfType<ToggleSwitch>().Single(t=>t.IsEffectivelyVisible));
            await Preview("heat-enabled");
            await CreativeClick("柱状图");
            Require(HasText("净增 -200 字") && HasText("净减"),"柱状图显示净减且保留日期");
            await Preview("bars");
            window.Width=780;await Task.Delay(200);await Preview("compact");
            window.Width=1440;await Task.Delay(200);
            var pref=Preferences.Load(Path.Combine(directory.FullName,"studio.json"));
            Require(pref.ShowNetLoss && pref.UseWritingBars,"净减开关及视图持久化");
            await CreativeClick("返回写作");
            editor.SelectionStart=editor.SelectionEnd=0;
            window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
            window.KeyReleaseQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
            await Task.Delay(100);
            var settings = window.OwnedWindows.OfType<Window>().Single();
            await DialogClick(settings, "写作");
            var goal = settings.GetVisualDescendants().OfType<TextBox>().Single();
            goal.Text = "0";
            await DialogClick(settings, "保存设置");
            Require(settings.IsVisible, "目标输入校验");
            goal.Text = "3500";
            await DialogClick(settings, "关于");
            Require(settings.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "应用版本"), "关于信息");
            await DialogClick(settings, "保存设置");
            Require(!settings.IsVisible && Preferences.Load(Path.Combine(directory.FullName, "studio.json")).Goal == 3500, "保存设置");
            window.UpdateLayout();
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
            bool Label(string s) => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.IsEffectivelyVisible && t.Text == s);
            editor.Focus();
            editor.CaretIndex = 0;
            window.KeyTextInput("天");
            window.KeyTextInput("亮");
            window.KeyTextInput("了。");
            window.KeyTextInput("𠮷");
            Require(editor.Text == "天亮了。𠮷" + initial, "中文和代理对输入");
            Require(text.SelectionStart == editor.CaretIndex && text.SelectionEnd == editor.CaretIndex, "输入后光标和选区同步");
            Undo();
            Require(editor.Text == "天亮了。" + initial, "句末标点结束当前撤销组");
            Undo();
            Require(editor.Text == initial && editor.CaretIndex == 0, "连续输入一次撤销");
            window.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
            window.KeyReleaseQwerty(PhysicalKey.Y, RawInputModifiers.Control);
            Require(editor.Text == "天亮了。" + initial, "整组重做");
            Undo();
            text.PreeditText = "hai";
            window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control);
            window.KeyReleaseQwerty(PhysicalKey.M, RawInputModifiers.Control);
            window.Close();
            Require(window.IsVisible && !window.OwnedWindows.Any() && editor.Text == initial, "候选文字未提交时不关闭或创建批注");
            text.PreeditText = null;
            await Click(Buttons("关闭提示").Single());
            editor.Focus();

            async Task MenuClick(string label)
            {
                window.UpdateLayout();
                var p = At(4);
                window.MouseMove(p);
                window.MouseDown(p, MouseButton.Right);
                window.MouseUp(p, MouseButton.Right);
                var menu = editor.ContextMenu!;
                await Task.Delay(120);
                Require(menu.IsOpen, "正文右键菜单可见");
                var item = menu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == label);
                Require(item.IsEnabled, "正文可用命令 " + label);
                var popup = TopLevel.GetTopLevel(item)!;
                var hit = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(hit);
                popup.MouseDown(hit, MouseButton.Left);
                popup.MouseUp(hit, MouseButton.Left);
                await Task.Delay(120);
            }
            editor.SelectionStart = 1;
            editor.SelectionEnd = 8;
            Require(Label($"选中 {WordCounter.Count(initial[1..8]).Words} 字"), "选区字数");
            await MenuClick("复制");
            Require(editor.SelectedText == initial[1..8] && await window.Clipboard!.TryGetTextAsync() == initial[1..8], "右键复制保留选区");
            await MenuClick("剪切");
            Require(editor.Text == initial.Remove(1, 7), "右键剪切");
            Undo();
            Require(editor.Text == initial, "撤销剪切");
            await window.Clipboard!.SetTextAsync("海风𠮷");
            editor.SelectionStart = 1;
            editor.SelectionEnd = 8;
            await MenuClick("粘贴");
            Require(editor.Text == initial[..1] + "海风𠮷" + initial[8..], "右键粘贴替换选区");
            Undo();
            Require(editor.Text == initial, "撤销粘贴");
            await MenuClick("全选");
            Require(editor.SelectedText == initial, "正文全选");
            editor.CaretIndex = 0;
            editor.SelectionStart = editor.SelectionEnd = 0;

            var reader = editor.GetVisualAncestors().OfType<ScrollViewer>().First();
            reader.Offset = default;
            await Task.Delay(100);
            var origin = At(2);
            var edge = reader.TranslatePoint(new Point(reader.Bounds.Width * .55, reader.Bounds.Height - 4), window)!.Value;
            window.MouseMove(origin);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            await Task.Delay(100);
            var early = editor.SelectionEnd;
            var y = reader.Offset.Y;
            await Task.Delay(320);
            Require(reader.Offset.Y > y && editor.SelectionEnd > early && editor.SelectionStart == 2, "停在下边缘持续滚动并扩展选区");
            window.MouseUp(edge, MouseButton.Left);
            await Task.Delay(80);
            var stopped = reader.Offset.Y;
            await Task.Delay(100);
            Require(reader.Offset.Y == stopped && editor.SelectedText == initial[2..editor.SelectionEnd], "松开鼠标后保留选区并停止滚动");
            var upStart = reader.TranslatePoint(new Point(reader.Bounds.Width * .45, reader.Bounds.Height * .6), window)!.Value;
            var upEdge = reader.TranslatePoint(new Point(reader.Bounds.Width * .45, 3), window)!.Value;
            window.MouseMove(upStart);
            window.MouseDown(upStart, MouseButton.Left);
            window.MouseMove(upEdge, RawInputModifiers.LeftMouseButton);
            await Task.Delay(320);
            window.MouseUp(upEdge, MouseButton.Left);
            Require(reader.Offset.Y < stopped && editor.SelectionEnd < editor.SelectionStart &&
                text.SelectionStart == editor.SelectionStart && text.SelectionEnd == editor.SelectionEnd, "上边缘反向拖选和显示范围同步");
            editor.CaretIndex = 0;
            editor.SelectionStart = editor.SelectionEnd = 0;
            reader.Offset = default;
            await Task.Delay(120);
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
            var firstCard = Buttons("回到原文")[0];
            editor.Focus();
            editor.CaretIndex = 0;
            window.KeyTextInput("序");
            Require(ReferenceEquals(firstCard, Buttons("回到原文")[0]), "引文未变时复用批注列表");
            await Click(firstCard);
            Require(editor.SelectionStart == 2 && editor.SelectionEnd == 9 && editor.SelectedText == initial[1..8], "输入后批注定位使用最新范围");
            Undo();
            Require(editor.Text == initial, "撤销批注前的输入");
            Undo();
            await Click(Buttons("章纲").Single());
            await Drag(31, 17);
            await Drag(3, 34);
            Require(editor.Text == initial, "拖选不应更改正文");
            Require(Buttons("添加批注 · Ctrl+M").Length == 1, "跨段选区可添加批注");
            await Drag(3, 9);
            window.KeyTextInput("替换");
            Require(editor.Text == initial[..3] + "替换" + initial[9..], "输入替换选中文字");
            Require(text.SelectionStart == 5 && text.SelectionEnd == 5, "替换后显示选区折叠到新光标");
            Undo();
            Require(editor.Text == initial, "撤销选区替换");
            var beats = Buttons("编辑情节点").Select(b => ((TextBlock)b.Content!).Text!).ToArray();
            Require(beats.Length == 4, "样例含四条情节点");
            await Click(Buttons("删除情节点")[1]);
            Require(Buttons("删除情节点").Length == 3, "删除第二个情节点");
            await Click(Buttons("撤销删除").Single());
            Require(Buttons("删除情节点").Length == 4, "撤销删除情节点");
            Require(Buttons("编辑情节点").Select(b => ((TextBlock)b.Content!).Text).SequenceEqual(beats), "撤销后保留所有情节点的原始顺序");
            await Click(Buttons("删除情节点")[1]);
            await Click(Buttons("批注").Single());
            await Click(Buttons("删除批注")[0]);
            Require(Buttons("删除批注").Length == 1 && editor.Text == initial, "删除批注不删除正文");
            Undo();
            await Task.Delay(60);
            Require(Buttons("删除批注").Length == 2, "Ctrl+Z 恢复批注");
            await Click(Buttons("删除批注")[0]);
            Require(Buttons("删除批注").Length == 1, "再次删除批注");
            editor.CaretIndex = 31;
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
            await core.TryCloseAsync();
            var shelfWindow = window = new StudioWindow(["--demo"], directory.FullName);
            shelfWindow.Show();
            try
            {
                for (var i = 0; i < 150 && !shelfWindow.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == initial); i++)
                    await Task.Delay(50);
                Require(Editor()?.CaretIndex == 31, "重新打开书架后恢复上次光标");
                using var txt = new MemoryStream("第一章 风起\r\n　海边\r\n\r\n𠮷\n第二章 信\n潮声"u8.ToArray());
                var import = shelfWindow.PreviewImport(txt, "新作品.txt");
                var preview = shelfWindow.OwnedWindows.OfType<Window>().Single();
                for (var i = 0; i < 100 && !preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("2 章") == true); i++)
                    await Task.Delay(30);
                await DialogClick(preview, "导入为新作品");
                await import.WaitAsync(TimeSpan.FromSeconds(5));
                Require(shelfWindow.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == "　海边\n\n𠮷"), "预览导入并打开首章");
                async Task WaitFor(Func<bool> condition, string reason)
                {
                    for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(30);
                    Require(condition(), reason);
                }
                async Task<Window> OpenDialog(Button b)
                {
                    await Click(b);
                    await WaitFor(() => window.OwnedWindows.OfType<Window>().Any(), "未打开对话框 " + AutomationProperties.GetName(b));
                    return window.OwnedWindows.OfType<Window>().Single();
                }
                bool Visible(string s) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == s);
                await DialogClick(await OpenDialog(Buttons("设置").Single()), "取消");
                async Task<Window> Command(string title, string label)
                {
                    var row = Buttons(title).Single(b => b.ContextMenu != null);
                    row.BringIntoView();
                    await Task.Delay(70);
                    var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    var menu = row.ContextMenu!;
                    await WaitFor(() => menu.IsOpen, "打开右键菜单 " + title);
                    await Task.Delay(100);
                    var items = menu.Items.OfType<MenuItem>().ToArray();
                    Require(items.Any(i => i.Header?.ToString() == "在资源管理器中显示稿库"), "显示稿库入口");
                    var command = items.Single(i => i.Header?.ToString() == label);
                    var top = TopLevel.GetTopLevel(command)!;
                    var p = command.TranslatePoint(new Point(command.Bounds.Width / 2, command.Bounds.Height / 2), top)!.Value;
                    top.MouseMove(p); top.MouseDown(p, MouseButton.Left); top.MouseUp(p, MouseButton.Left);
                    await WaitFor(() => window.OwnedWindows.OfType<Window>().Any(), "菜单命令 " + label);
                    return window.OwnedWindows.OfType<Window>().Single();
                }
                async Task Fill(string item, string action, string value)
                {
                    var original = Buttons(item).Single(b => b.ContextMenu != null);
                    var d = await Command(item, action);
                    d.GetVisualDescendants().OfType<TextBox>().Single().Text = value;
                    await DialogClick(d, "确定");
                    // The dialog closes before the asynchronous save replaces the outline rows.
                    await WaitFor(() => !d.IsVisible && !window.GetVisualDescendants().Contains(original)
                        && Buttons(action is "重命名章节" or "重命名卷" or "新建章节" or "新建卷" ? value : item)
                            .Any(b => b.ContextMenu != null && b.Bounds.Height > 0), "等待目录更新 " + action);
                }
                async Task DragBefore(string source, string target)
                {
                    var from = Buttons(source).Single(b => b.ContextMenu != null);
                    var to = Buttons(target).Single(b => b.ContextMenu != null);
                    var handle = ((Grid)from.Content!).Children[0];
                    var point = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
                    var end = to.TranslatePoint(new Point(50, to.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(end, MouseButton.Left);
                    await WaitFor(() =>
                    {
                        var one = Buttons(source).SingleOrDefault(b => b.ContextMenu != null);
                        var two = Buttons(target).SingleOrDefault(b => b.ContextMenu != null);
                        return one != null && two != null && one != from && one.Bounds.Y < two.Bounds.Y;
                    }, "拖动章序 " + source + " 到 " + target + " 前");
                }
                await DragBefore("第二章 信", "第一章 风起");
                await DragBefore("第一章 风起", "第二章 信");
                Require(Buttons("删除章节").Length == 0, "无常驻删除按钮");
                await Fill("第二章 信", "添加摘要", "右键摘要");
                await Fill("第二章 信", "添加情节点", "右键情节点");
                await Fill("第二章 信", "重命名章节", "第二章 新信");
                Require(Visible("第一章 风起") && !Visible("右键摘要"), "未切换到被操作的章");
                await Fill("第一章 风起", "新建卷", "试验卷");
                await Fill("试验卷", "重命名卷", "第三卷");
                await Fill("第三卷", "新建章节", "第九章 浪");
                await WaitFor(() => Visible("第九章 浪"), "新章打开");
                await DialogClick(await Command("第三卷", "删除卷"), "移入回收站");
                await WaitFor(() => Buttons("撤销删除").Length == 1 && !Visible("第三卷") && Visible("右键摘要") && Visible("右键情节点"), "卷删除选择上一章并保留章纲");
                Undo();
                await WaitFor(() => Visible("卷已恢复") && Buttons("第九章 浪").Length == 1 && Buttons("第一章 风起").Length == 1, "撤销整卷删除");
                await Click(Buttons("第一章 风起").Single());
                await DialogClick(await Command("第一章 风起", "删除章节"), "取消");
                Require(Visible("第一章 风起"), "取消删除后目录不变");
                await DialogClick(await Command("第一章 风起", "删除章节"), "移入回收站");
                await WaitFor(() => !Visible("第一章 风起") && Visible("第二章 新信"), "删首章后保留原章号");
                Require(window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == "潮声"), "自动切到下一章");
                await Click(Buttons("打开书架").Single());
                await WaitFor(() => Buttons("回收站").Length == 1, "书架入口");
                int AutoCopies() => Directory.GetFiles(Path.Combine(directory.FullName, "backups"), "Everleaf-auto-*.zip").Length;
                await window.ScheduledBackup();
                var copiesBeforeDeletion = AutoCopies();
                var remove = Buttons("删除作品").Single(b => ToolTip.GetTip(b)?.ToString() == "删除作品 · 新作品");
                remove.BringIntoView();
                await Task.Delay(180);
                await DialogClick(await OpenDialog(remove), "移入回收站");
                await WaitFor(() => Buttons("新作品").Length == 0 && !Visible("返回写作"), "删除最近作品后无残留入口");
                await window.ScheduledBackup();
                Require(AutoCopies() == copiesBeforeDeletion + 1, "删除当前作品后没有打开章节也要定时备份");
                await DialogClick(await OpenDialog(Buttons("回收站").Single()), "恢复");
                await WaitFor(() => Buttons("新作品").Length == 1, "恢复作品");
                await window.ScheduledBackup();
                Require(AutoCopies() == copiesBeforeDeletion + 2, "仅在书架恢复作品后也要定时备份");
                await DialogClick(await OpenDialog(Buttons("回收站").Single()), "恢复");
                await WaitFor(() => Visible("章节已恢复"), "恢复其中章节");
                var tile = Buttons("新作品").Single();
                tile.BringIntoView();
                await Task.Delay(180);
                await Click(tile);
                await WaitFor(() => Visible("第二章 新信") && Visible("第一章 风起"), "恢复后标题不变");
            }
            finally
            {
                shelfWindow.Close();
                for (int i = 0; i < 100 && shelfWindow.IsVisible; ++i) await Task.Delay(25);
            }
            Require(!window.IsVisible, "关闭时备份完成");
            var backups = Path.Combine(directory.FullName, "backups");
            var latest = new DirectoryInfo(backups).GetFiles("Everleaf-auto-*.zip").OrderByDescending(f => f.Name).First();
            Require(Directory.GetFiles(backups, "Everleaf-auto-*.zip").Length >= 3, "启动和两次退出均产生独立备份");
            var rescue = directory.CreateSubdirectory("rescue");
            var source = rescue.CreateSubdirectory("backups");
            File.Copy(latest.FullName, Path.Combine(source.FullName, latest.Name));
            File.WriteAllText(Path.Combine(rescue.FullName, "data.db"), "损坏的测试库");
            window = new StudioWindow([], rescue.FullName);
            window.Show();
            async Task<Window> RecoveryDialog(string title)
            {
                for (int i = 0; i < 100; i++)
                {
                    if (window.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.Title == title) is { } d) return d;
                    await Task.Delay(40);
                }
                throw new Exception("缺少恢复窗口 " + title);
            }
            await DialogClick(await RecoveryDialog("稿库无法打开"), "选择备份");
            await DialogClick(await RecoveryDialog("恢复书架"), "选择");
            await DialogClick(await RecoveryDialog("确认恢复整个个人书架"), "确认恢复");
            for (int i = 0; i < 100 && Buttons("新作品").Length == 0; i++) await Task.Delay(40);
            Require(Buttons("新作品").Length == 1 && File.ReadAllText(Path.Combine(rescue.GetDirectories("before-restore-*").Single().FullName, "data.db")) == "损坏的测试库",
                "恢复退出备份并保留损坏原件");
            Console.WriteLine("PASS automatic backup, startup rescue, settings, TXT preview and import, typing groups, IME preedit, clipboard menu, selection count, edge scroll, drag, replace, undo, delete beats and comments, reopen, delete and restore books/chapters, outline menus, volume undo, stable titles");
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

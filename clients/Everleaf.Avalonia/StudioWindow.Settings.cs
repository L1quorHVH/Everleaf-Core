using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private void Settings() => Run(ShowSettings);

    private async Task ShowSettings()
    {
        var d = Dialog("设置", 728, 620);
        d.MinWidth = 480; d.MinHeight = 360;
        var theme = new ComboBox { FontFamily = ui, ItemsSource = new[] { "暖纸", "清白", "夜航" }, SelectedItem = prefs.Theme, Width = 156 };
        var font = new ComboBox { FontFamily = ui, ItemsSource = new[] { "青笺宋体", "系统黑体" }, SelectedIndex = prefs.Sans ? 1 : 0, Width = 156 };
        var size = new Slider { Minimum = 80, Maximum = 140, TickFrequency = 5, IsSnapToTickEnabled = true, Value = prefs.Zoom, Width = 158 };
        var spacing = new Slider { Minimum = 1.5, Maximum = 2.4, Value = prefs.Spacing, Width = 158 };
        var goal = new TextBox { Text = prefs.Goal.ToString(), Width = 120, MaxLength = 6 };
        var scale = T("", 13, muted);
        var leading = T("", 13, muted);
        var sample = Wrap("风停了，港口的灯一盏盏亮了起来。\n他把那封信收进大衣内袋。");
        var preview = Box(sample, rail, new(18, 9), 9);
        preview.BorderBrush = rule; preview.BorderThickness = new(1);
        void Preview()
        {
            scale.Text = $"{size.Value:0}%";
            leading.Text = $"{spacing.Value:0.00}";
            sample.FontSize = 19 * size.Value / 100;
            sample.LineHeight = sample.FontSize * (spacing.Value + .59);
            sample.FontFamily = font.SelectedIndex == 1 ? ui : serif;
            preview.Background = Brush(theme.SelectedIndex switch { 2 => "#192322", 1 => "#ffffff", _ => "#fffefa" });
            sample.Foreground = Brush(theme.SelectedIndex == 2 ? "#e1e5db" : "#252f2c");
        }
        size.ValueChanged += (_, _) => Preview();
        spacing.ValueChanged += (_, _) => Preview();
        theme.SelectionChanged += (_, _) => Preview();
        font.SelectionChanged += (_, _) => Preview();
        Preview();

        Control Field(string title, Control field) => Row("*,Auto", T(title, 15), field);
        var appearance = Stack(12, Field("界面主题", theme), Field("正文字体", font),
            Field("字号缩放", Line(12, scale, size)), Field("行距", Line(12, leading, spacing)), preview);
        var writing = Stack(16, Field("每日写作目标", Line(8, goal, T("字", 14, muted))),
            Wrap("目标按当天净增字数计算，导入的稿件不会增加今日进度。", 14, muted));
        var data = Stack(12, T(ShelfName, 17, ink, true),
            Wrap("当前书架独立保存稿件与设置。数据目录可选中复制。", 14, muted),
            Box(new SelectableTextBlock { Text = folder, TextWrapping = TextWrapping.Wrap, Foreground = ink }, rail, new(14), 8),
            Wrap("正文保存在 data.db，偏好保存在 studio.json。自动保存会更新当前稿，重要作品请另行备份。", 14, muted));
        var archive = false;
        var migrate = false;
        var openCopy = false;
        data.Children.Add(B(T("打开迁移副本", 14, accent), () => { openCopy = true; d.Close(); }, "打开迁移副本"));
        data.Children.Add(B(T("导出整库开放归档", 14, accent), () => { archive = true; d.Close(); }, "导出整库开放归档"));
        data.Children.Add(B(T("迁移旧版 WinUI 稿库", 14, accent), () => { migrate = true; d.Close(); }, "迁移旧版 WinUI 稿库"));
        var assembly = typeof(StudioWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "开发版";
        var about = Stack(18, Logo(), T("青笺  ·  桌面写作工作室", 17, ink, true),
            Field("应用版本", T(version.Split('+')[0])),
            Field("运行环境", T($".NET {Environment.Version}  ·  {RuntimeInformation.ProcessArchitecture}")),
            Field("开源许可", T("MIT  ·  © 2026 L1quorHVH")),
            new SelectableTextBlock { Text = "https://github.com/L1quorHVH/Everleaf-Core", Foreground = accent, TextWrapping = TextWrapping.Wrap });

        string? restorePath = null;
        var interval = new ComboBox
        {
            ItemsSource = new[] { "每 15 分钟", "每 30 分钟", "每 60 分钟", "关闭" },
            SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, prefs.BackupMinutes)), Width = 156, FontFamily = ui
        };
        var retention = Options(Retention.Select(days => $"{days} 天"), Array.IndexOf(Retention, DailyDays));
        retention.Width = 156;
        var backups = BackupPanel(d, interval, retention, path => { restorePath = path; d.Close(); });
        var sections = new (string Name, Control View)[] { ("外观", appearance), ("写作", writing), ("备份与恢复", backups), ("数据", data), ("关于", about) };
        var menu = Stack(5);
        var pane = new Border();
        void Select(int index)
        {
            for (int i = 0; i < menu.Children.Count; i++)
                ((Button)menu.Children[i]).Background = i == index ? active : Brushes.Transparent;
            pane.Child = sections[index].View;
        }
        foreach (var section in sections)
        {
            var index = menu.Children.Count;
            var button = B(T(section.Name, 15), () => Select(index), section.Name, true);
            button.Padding = new(16, 10);
            menu.Children.Add(button);
        }
        Select(0);
        var error = T("", 13, muted);
        var reset = B(T("恢复默认设置", 14, accent), () =>
        {
            var defaults = new Preferences();
            theme.SelectedItem = defaults.Theme; font.SelectedIndex = defaults.Sans ? 1 : 0;
            size.Value = defaults.Zoom; spacing.Value = defaults.Spacing; goal.Text = defaults.Goal.ToString();
            interval.SelectedIndex = 0; retention.SelectedIndex = 1;
            error.Text = "保存后生效";
        });
        var save = Primary("保存设置", () =>
        {
            if (!int.TryParse(goal.Text, out var n) || n < 1 || n > 999999)
            {
                Select(1); goal.Focus(); error.Text = "目标须为 1 至 999999 的整数"; return;
            }
            var next = prefs with { Theme = theme.SelectedItem as string ?? "暖纸", Sans = font.SelectedIndex == 1,
                Zoom = size.Value, Spacing = spacing.Value, Goal = n, BackupMinutes = Intervals[Math.Max(0, interval.SelectedIndex)],
                BackupDays = Retention[Math.Max(0, retention.SelectedIndex)] };
            try { next.Save(prefPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error.Text = "无法保存，请检查目录权限"; return;
            }
            if (next.BackupMinutes != prefs.BackupMinutes) nextBackup = 0;
            prefs = next;
            d.Close(true);
        });
        var bottom = Row("Auto,*,Auto", reset, Box(error, pad: new(8, 0)), Line(10, B(T("取消"), () => d.Close()), save));
        var main = Layout("150,*", "*", Box(menu, rail, new(12, 20)), Scroll(Box(pane, pad: new(24, 22))));
        d.Content = Box(Rows("Auto,*,Auto",
            Edge(Row("*,Auto", T("设置", 23, ink, true, serif), T(ShelfName, 13, muted)), rule, new(0, 0, 0, 1), pad: new(24, 16)),
            main, Edge(bottom, rule, new(0, 1, 0, 0), pad: new(18, 13))), paper);
        var savedSettings = await d.ShowDialog<bool>(this);
        if (openCopy) { await OpenMigration(); return; }
        if (archive) { await ArchiveLibrary(); return; }
        if (migrate) { await MigrateLibrary(); return; }
        if (restorePath != null) { await RestoreLibrary(restorePath); return; }
        if (!savedSettings) return;
        Palette();
        if (showingShelf) ShowShelf();
        else RenderWriter();
    }
}

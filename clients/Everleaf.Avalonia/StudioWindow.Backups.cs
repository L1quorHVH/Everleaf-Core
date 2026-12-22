using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Everleaf.Application;
using Everleaf.Hosting;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private DateTime? lastSaved;
    private void SaveFailure(string error)
    {
        if (core.Snapshot.Editor == null) { Notice(error); return; }
        Notice("保存失败，当前稿仍在窗口中。", saveError: error);
    }

    private void EmergencyCopy() => Run(async () =>
    {
        var snapshot = Current;
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择另存当前章的目录" });
        if (folders.Count == 0) return;
        using var target = folders[0];
        var directory = target.TryGetLocalPath() ?? throw new IOException("请选择本机目录。");
        var file = await SaveEmergencyText(directory, snapshot);
        Notice("已另存本章纯文本，原稿仍需保存。\n" + file);
    });

    internal static async Task<string> SaveEmergencyText(string directory, EditorSnapshot snapshot)
    {
        var path = Path.Combine(directory, $"Everleaf-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.txt");
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8);
        await writer.WriteLineAsync(snapshot.Metadata.Title);
        await writer.WriteAsync(snapshot.View.Text);
        return path;
    }

    private bool checkingBackup, pendingBackup;
    private long nextBackup;
    private string? backupWarning;
    private string BackupFolder => Path.Combine(folder, "backups");
    private static readonly int[] Retention = [7, 30, 90, 365];
    private int DailyDays => Retention.Contains(prefs.BackupDays) ? prefs.BackupDays : 30;
    private static readonly int[] Intervals = [15, 30, 60, 0];

    private void ScheduleNext()
    {
        int minutes = Intervals.Contains(prefs.BackupMinutes) ? prefs.BackupMinutes : 15;
        nextBackup = minutes == 0 || core.Snapshot.StoreInfo.IsReadOnly ? long.MaxValue :
            Environment.TickCount64 + minutes * 60_000L;
    }

    internal async Task ScheduledBackup()
    {
        if (checkingBackup || closed || closing) return;
        ScheduleNext();
        if (nextBackup == long.MaxValue || core.Snapshot.RequiresReopen) return;
        checkingBackup = true;
        bool changed = pendingBackup;
        pendingBackup = false;
        try
        {
            // The core's exit policy forces a fresh snapshot. Otherwise it checks the daily copy and mirror.
            var status = Ok(await core.RunAutomaticBackupsAsync(atExit: changed, dailyRetentionDays: DailyDays));
            if (!showingShelf && core.Snapshot.Editor != null && !busy) Metrics();
            var problem = status.LocalError != null ? "本地备份失败，稍后重试。" + status.LocalError :
                status.SettingsError != null ? "备份设置无法读写。" + status.SettingsError :
                status.WaitingForMirror ? "镜像未同步，本机备份已保留。" + status.MirrorError : null;
            if (problem != null && problem != backupWarning && !busy && !closing && undoDeletion == null) Notice(problem);
            backupWarning = problem;
            if (status.LocalError != null) pendingBackup = true;
        }
        catch (Exception ex)
        {
            pendingBackup = true;
            backupWarning = "备份检查失败。" + ex.Message;
            if (!closing && !busy && undoDeletion == null) Notice(backupWarning);
        }
        finally { checkingBackup = false; }
    }

    private async Task<bool> ConfirmAction(Window owner, string title, string detail, string confirm)
    {
        var d = Dialog(title, 510, 326);
        var cancel = B(T("取消"), () => d.Close());
        var actions = Line(12, cancel, Primary(confirm, () => d.Close(true)));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        d.Content = Box(Rows("Auto,*,Auto", T(title, 21, ink, true),
            Scroll(Box(Wrap(detail, 15, ink, 26), pad: new(0, 14))), actions), paper, new(24));
        d.Opened += (_, _) => cancel.Focus();
        return await d.ShowDialog<bool>(owner);
    }

    private FileInfo[] Copies() => !Directory.Exists(BackupFolder) ? [] :
        new DirectoryInfo(BackupFolder).EnumerateFiles("*.zip")
            .Where(f => f.Name.StartsWith("Everleaf-auto-") || f.Name.StartsWith("Everleaf-manual-") || f.Name.StartsWith("before-restore-"))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();

    private async Task<string?> ChooseArchive(Window owner)
    {
        var d = Dialog("恢复书架", 620, 520);
        var list = Stack(6);
        var error = Wrap("", 13, muted, 21);
        try
        {
            foreach (var file in Copies())
            {
                var kind = file.Name.StartsWith("before-") ? "恢复前保留" : file.Name.StartsWith("Everleaf-auto-") ? "自动备份" : "手动备份";
                var pick = B(T("选择", 14, accent, true), () => d.Close(file.FullName), "选择备份");
                ToolTip.SetTip(pick, file.Name);
                list.Children.Add(Edge(Row("*,Auto", Stack(5, T($"{file.LastWriteTime:yyyy-MM-dd  HH:mm:ss}    {kind}", 15),
                    T($"{file.Length / 1024d:N1} KiB  ·  {file.Name[^Math.Min(12, file.Name.Length)..]}", 12, muted)), pick),
                    rule, new(0, 0, 0, 1), pad: new(0, 10)));
            }
            if (list.Children.Count == 0) list.Children.Add(Wrap("本机还没有备份，可以选择其他位置的 ZIP 文件。", 14, muted));
        }
        catch (Exception ex) { error.Text = ex.Message; }
        var browse = B(T("选择其他 ZIP", 14, accent, true), async () =>
        {
            try
            {
                var files = await d.StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = "选择青笺整库备份", AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("青笺备份") { Patterns = ["*.zip"] }]
                });
                if (files.Count == 0) return;
                using var file = files[0];
                d.Close(file.TryGetLocalPath() ?? throw new IOException("请先将备份下载到本机。"));
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }, "选择其他 ZIP");
        d.Content = Box(Rows("Auto,Auto,*,Auto", Row("*,Auto", T("恢复书架", 22, ink, true), browse),
            Wrap("选择备份后还需确认。只找回一章可在写作页打开「版本」。", 14, muted),
            Scroll(list), Row("*,Auto", error, B(T("取消"), () => d.Close()))), paper, new(24));
        var path = await d.ShowDialog<string?>(owner);
        if (path == null) return null;
        var target = ShelfName;
        return await ConfirmAction(owner, "确认恢复整个" + target,
            $"将替换{target}中的全部作品、章节、历史和附件。系统先校验备份，保留现有稿库后再恢复。外观与偏好设置不变。\n\n{path}",
            "确认恢复") ? path : null;
    }

    private async Task<RecoveredWorkspace?> RescueLibrary(string path, string diagnostic)
    {
        while (await ConfirmAction(this, "稿库无法打开", diagnostic + "\n\n可以从备份恢复。原文件会单独保留，取消将退出应用。", "选择备份"))
        {
            if (await ChooseArchive(this) is not { } archive) return null;
            var recovered = await EverleafRuntime.RecoverAsync(new(path), archive);
            if (recovered.IsSuccess) return recovered.Value;
            diagnostic = recovered.Error!.Diagnostic;
        }
        return null;
    }

    private async Task RestoreLibrary(string path)
    {
        var result = await core.RestoreBackupAsync(path);
        if (!result.IsSuccess && !core.Snapshot.RequiresReopen) throw new IOException(result.Error!.Diagnostic);
        DismissDeletion();
        showingShelf = true; shell.IsVisible = false;
        if (shelfPage != null) { surface.Children.Remove(shelfPage); shelfPage = null; }
        book = null!; chapters = []; versions = []; folded.Clear(); displayedChapter = null;
        pendingBackup = false; lastSaved = null;
        prefs.LastBook = null; prefs.Chapters.Clear(); prefs.Positions.Clear();
        if (!result.IsSuccess) { Notice(result.Error!.Diagnostic + " 请关闭后重新打开应用。"); return; }
        shelf = Ok(await core.ReadShelfAsync());
        ShowShelf();
        Notice("书架已恢复。旧稿保留在 " + result.Value!.RetainedDirectory);
        prefs.Save(prefPath);
    }

    private Control BackupPanel(Window d, ComboBox interval, ComboBox retention, Action<string> restore)
    {
        var status = Wrap(backupWarning ?? "", 13, muted, 21);
        var latest = T("", 14, accent, true);
        var mirror = Wrap("", 13, muted, 21);
        var controls = Stack(12);
        var running = false;
        d.Closing += (_, e) => { if (running) e.Cancel = true; };

        void Refresh()
        {
            var last = Copies().FirstOrDefault();
            latest.Text = last == null ? "暂无本机备份" : $"最近备份   {last.LastWriteTime:yyyy-MM-dd HH:mm:ss}";
        }

        async Task Execute(Func<Task> action)
        {
            if (running) return;
            running = true;
            ((Control)d.Content!).IsEnabled = false;
            try { await action(); Refresh(); }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { running = false; ((Control)d.Content!).IsEnabled = true; }
        }

        Button Act(string label, Func<Task> action) =>
            B(T(label, 14, accent, true), () => _ = Execute(action), label);
        var local = Act("立即备份", async () =>
        {
            var name = $"Everleaf-manual-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
            Ok(await core.CreateBackupAsync(Path.Combine(BackupFolder, name)));
            status.Text = "手动备份已保存，不参与自动清理。";
        });
        var external = Act("另存 ZIP", async () =>
        {
            var folders = await d.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择手动备份的保存目录" });
            if (folders.Count == 0) return;
            using var destination = folders[0];
            var directory = destination.TryGetLocalPath() ?? throw new IOException("请选择本机目录。");
            var file = Path.Combine(directory, $"Everleaf-manual-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
            Ok(await core.CreateBackupAsync(file));
            status.Text = "已另存到 " + file;
        });
        var choose = B(T("从备份恢复", 14, accent, true), async () =>
        {
            try { if (await ChooseArchive(d) is { } path) restore(path); }
            catch (Exception ex) { status.Text = ex.Message; }
        }, "从备份恢复");
        var setMirror = Act("选择目录", async () =>
        {
            var folders = await d.StorageProvider.OpenFolderPickerAsync(new() { Title = "选择稿库之外的镜像目录" });
            if (folders.Count == 0) return;
            using var selected = folders[0];
            var path = selected.TryGetLocalPath() ?? throw new IOException("请选择本机可访问的目录。");
            Ok(await core.SetBackupMirrorAsync(path));
            mirror.Text = path;
            var check = Ok(await core.RunAutomaticBackupsAsync(atExit: true, dailyRetentionDays: DailyDays));
            status.Text = check.LocalError ?? check.MirrorError ?? check.SettingsError ?? "已备份并同步到镜像目录。";
        });
        var clear = Act("断开镜像", async () =>
        {
            Ok(await core.SetBackupMirrorAsync(null)); mirror.Text = "未设置";
            status.Text = "已断开，原镜像文件仍保留。";
        });
        controls.Children.Add(Row("*,Auto", T("自动备份", 16, ink, true), interval));
        controls.Children.Add(Row("*,Auto", T("每日快照保留", 15, ink), retention));
        controls.Children.Add(Wrap("每天首次打开、修改后定时备份，退出时再备份。另保留最近 30 份及每月一份。", 13, muted, 22));
        controls.Children.Add(Box(Stack(6, latest, new SelectableTextBlock { Text = BackupFolder, Foreground = muted, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new WrapPanel { Children = { local, external, choose } }), rail, new(14, 11), 8));
        controls.Children.Add(Row("*,Auto", T("备份镜像", 15, ink, true), Line(4, setMirror, clear)));
        controls.Children.Add(mirror);
        controls.Children.Add(Wrap("间隔随设置保存。手动备份、恢复和镜像操作立即生效。镜像仅同步自动备份，建议选择另一块磁盘。", 13, muted, 21));
        controls.Children.Add(status);
        controls.AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                Refresh();
                mirror.Text = Ok(await core.ReadBackupMirrorAsync()) ?? "未设置";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        controls.IsEnabled = !core.Snapshot.StoreInfo.IsReadOnly;
        return controls;
    }
}

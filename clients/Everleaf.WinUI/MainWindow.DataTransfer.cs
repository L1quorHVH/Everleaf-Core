using Everleaf.Client;
using BackupStatus = Everleaf.Application.BackupState;
using System.Text;
using Everleaf.Core.Export;
using Everleaf.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Everleaf;

public sealed partial class MainWindow
{
    private WorkspaceBackups? _automaticBackups;
    private Task? _scheduledBackup;
    private Task? _manualBackup;
    private DateTime _nextBackupCheck = DateTime.MinValue;
    private bool _restoring;
    private bool HasBackupAccess => !_lab && _directory is not null && _service?.IsReadOnly != true;
    private string DatabasePath => Path.Combine(_directory!, "data.db");

    private void InitializeDataDirectory()
    {
        Directory.CreateDirectory(_directory!);
        // 数据目录的租约由 EverleafRuntime 持有，窗口只选择平台路径。
    }

    private async Task OpenDataAsync()
    {
        var initial = await Task.Run(() =>
        {
            var storage = _service ?? WorkspaceClient.Open(DatabasePath);
            try { return (Storage: storage, Shelf: storage.ReadShelf()); }
            catch
            {
                if (_service is null) storage.Dispose();
                throw;
            }
        });
        _service = initial.Storage;
        _automaticBackups = new WorkspaceBackups(initial.Storage);
        RenderShelf(initial.Shelf);
        if (initial.Shelf.Books.FirstOrDefault() is { } first) await LoadWriterAsync(first.Id);
        else ShowShelf();
        if (!_service.StartupWarnings.IsEmpty) SetNotice(string.Join(Environment.NewLine, _service.StartupWarnings));
    }

    private async void ExportBookText_Click(object sender, RoutedEventArgs e) => await ExportBookAsync(false);
    private async void ExportBookDocx_Click(object sender, RoutedEventArgs e) => await ExportBookAsync(true);

    private Task ExportBookAsync(bool docx) => NavigateAsync(async service =>
    {
        if (IsShelf || _outline is not { } book) return;
        StylePack? pack = null;
        if (docx)
        {
            var template = new ComboBox { Header = "排版模板", ItemsSource = StylePack.Presets.Select(style => style.Name).ToArray(), SelectedIndex = 0 };
            var choice = MakeDialog("导出整书 DOCX", template);
            choice.PrimaryButtonText = "选择保存位置";
            if (await choice.ShowAsync() != ContentDialogResult.Primary) return;
            pack = StylePack.Presets[template.SelectedIndex];
        }
        var target = await SelectOutputAsync(book.Title, docx ? "Word 文档" : "纯文本", docx ? ".docx" : ".txt");
        if (target is null) return;
        var chapter = _opened?.ChapterId;
        var path = target.Path;
        await Task.Run(() =>
        {
            var snapshot = service.PrepareBookExport(book.Id, chapter);
            WriteExportFile(path, output =>
            {
                service.WriteExport(snapshot, pack, output);
            });
        });
        SetNotice($"整书已导出到 {path}");
    });

    private async void ExportData_Click(object sender, RoutedEventArgs e) => await NavigateAsync(async service =>
    {
        var target = await SelectOutputAsync("Everleaf 全部数据", "ZIP 压缩包", ".zip");
        if (target is null) return;
        var path = target.Path;
        await Task.Run(() => WriteExportFile(path, service.ExportOpenArchive));
        SetNotice($"全部数据已导出到 {path}");
    });

    private async Task<StorageFile?> SelectOutputAsync(string name, string description, string extension)
    {
        var fileName = new string(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim(' ', '.');
        var picker = new FileSavePicker { SuggestedFileName = fileName.Length == 0 ? "Everleaf" : fileName };
        picker.FileTypeChoices.Add(description, [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSaveFileAsync();
    }

    private static void WriteExportFile(string path, Action<Stream> write)
    {
        // 先生成到目标同目录的临时文件。写入失败时，原来的导出文件不受影响。
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".everleaf-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static void WriteExportText(Stream output, string manuscript)
    {
        using var text = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        text.Write(manuscript);
    }

    private async Task<StorageFolder?> SelectFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFolderAsync();
    }

    private async void ManualBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!HasBackupAccess || _manualBackup is { IsCompleted: false }) return;
        await NavigateAsync(async service =>
        {
            var folder = await SelectFolderAsync();
            if (folder is null) return;
            var name = $"Everleaf-手动-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
            var path = Path.Combine(folder.Path, name);
            await (_manualBackup = WriteManualBackupAsync(service, path));
        });
    }

    private async Task WriteManualBackupAsync(WorkspaceClient service, string path)
    {
        try
        {
            await Task.Run(() => service.CreateBackup(path));
            SetNotice($"备份已保存到 {path}");
        }
        catch (Exception error)
        {
            BackupInfo.Message = $"{path} · {error.Message}";
            BackupInfo.IsOpen = true;
        }
    }

    private async void BackupSettings_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync(openBackup: true);

    private void CheckScheduledBackup()
    {
        if (_opening || _closing || _restoring || _navigating || _exporting || IsSettings || Editor.IsComposing ||
            _automaticBackups is null || _service is not { IsReadOnly: false } ||
            _scheduledBackup is { IsCompleted: false } || DateTime.UtcNow < _nextBackupCheck) return;
        _nextBackupCheck = DateTime.UtcNow.AddMinutes(5);
        // 核心备份会短暂进入切换状态；先排空输入并暂停编辑，不能在后台拒绝正在提交的输入。
        _scheduledBackup = NavigateAsync(service => RunAutomaticBackupAsync(service));
    }

    private async Task RunAutomaticBackupAsync(WorkspaceClient service, bool atExit = false)
    {
        try
        {
            var status = await Task.Run(() => _automaticBackups!.Run(service, atExit));
            BackupButton.Content = status.MirrorDirectory is null ? "仅本机备份" : status.WaitingForMirror ? "镜像待连接" : "备份";
            ToolTipService.SetToolTip(BackupButton, MirrorLabel(status));
            var warning = status.LocalError is { } local ? $"本机备份失败，稍后会重试。{local}" :
                status.SettingsError is { } settings ? $"备份设置无法读取或保存。{settings}" :
                status.MirrorOverdue ? $"镜像备份已 7 天未完成。{status.MirrorError}" : null;
            BackupInfo.Message = warning ?? "";
            BackupInfo.IsOpen = warning is not null;
        }
        catch (Exception error)
        {
            BackupInfo.Message = $"暂时无法完成自动备份。{error.Message}";
            BackupInfo.IsOpen = true;
        }
    }

    private static string MirrorLabel(BackupStatus status)
    {
        if (status.MirrorDirectory is null) return "仅本机备份";
        var last = status.LastMirror is { } time ? $"上次镜像：{time.LocalDateTime:yyyy-MM-dd HH:mm}" : "尚无成功的镜像";
        return status.WaitingForMirror ? $"等待镜像目录恢复。{last}" : last;
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!HasBackupAccess || _opening || _closing || _navigating || _exporting || _restoring) return;
        _restoring = true;
        var previousShelf = IsShelf;
        var previousWriter = WriterPage.Visibility;
        var maintenance = false;
        var switched = false;
        string? result = null;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".zip");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var path = file.Path;
            var confirm = MakeDialog("恢复整库", new TextBlock
            {
                Text = $"将用 {file.Name} 替换此数据目录下的全部作品和历史。\n可读的当前库会先备份，原文件也会保留。",
                TextWrapping = TextWrapping.Wrap
            });
            confirm.PrimaryButtonText = "校验并恢复";
            confirm.DefaultButton = ContentDialogButton.Close;
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            if (!Editor.DrainCommittedInput()) throw new InvalidOperationException("请确认或取消输入法候选，再恢复备份。");

            maintenance = true;
            _navigating = true;
            _saveTimer.Stop();
            Editor.IsEnabled = false;
            SummaryInput.IsEnabled = false;
            BeatsInput.IsEnabled = false;
            ShelfPage.Visibility = Visibility.Collapsed;
            WriterPage.Visibility = Visibility.Collapsed;
            ShowMaintenance("正在暂停保存和备份…", showRestoreButton: false);

            // 正文与章纲会更新当前编辑会话。必须等待保存真正结束，再恢复编辑或替换数据库。
            if (_autosave is { } autosave && !await autosave.FlushAsync())
                throw new InvalidOperationException(autosave.Error?.Message ?? "当前稿件未能保存。");
            await SaveOutlineDraftAsync();
            try
            {
                await Task.WhenAll(_scheduledBackup ?? Task.CompletedTask, _manualBackup ?? Task.CompletedTask)
                    .WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException error)
            {
                throw new IOException("仍有备份在进行，请稍后重试。", error);
            }

            ShowMaintenance("正在校验备份、保留旧库并恢复…", showRestoreButton: false);
            string prior;
            if (_service is null || _service.RequiresReopen)
            {
                _service?.Dispose();
                _service = null;
                var recovered = await Task.Run(() => WorkspaceClient.Recover(DatabasePath, path));
                _service = recovered.Client;
                prior = recovered.RetainedDirectory;
            }
            else prior = await Task.Run(() => _service.RestoreBackup(path));
            switched = true;
            ++_progressRequest;
            _chapterInSession.Clear();
            AttachEditor(null);
            _opened = null;
            _outline = null;
            await OpenDataAsync();
            _nextBackupCheck = DateTime.MinValue;
            result = $"恢复完成。旧库保留在 {prior}";
        }
        catch (Exception error) { result = error.Message; }
        finally
        {
            _restoring = false;
            if (maintenance)
            {
                _navigating = false;
                if (WorkspaceClient.HasInterruptedRestore(DatabasePath) || _service?.RequiresReopen == true)
                {
                    AttachEditor(null);
                    _opened = null;
                    _outline = null;
                    _automaticBackups = null;
                    // 保留运行时引用直到窗口关闭，避免丢失仍持有目录租约的故障会话。
                    ShowMaintenance("恢复尚未回滚完成。请关闭并重新打开 Everleaf。", showRestoreButton: false);
                }
                else if (_service is null) ShowMaintenance(result ?? "请选择备份恢复稿件。", showRestoreButton: true);
                else
                {
                    MaintenancePane.Visibility = Visibility.Collapsed;
                    WritingActions.IsHitTestVisible = true;
                    Breadcrumb.IsHitTestVisible = true;
                    if (!switched)
                    {
                        WriterPage.Visibility = previousWriter;
                        ShelfPage.Visibility = previousShelf ? Visibility.Visible : Visibility.Collapsed;
                    }
                    Editor.IsEnabled = !IsShelf && _chapter is not null;
                    SummaryInput.IsEnabled = _opened?.IsReadOnly == false;
                    BeatsInput.IsEnabled = SummaryInput.IsEnabled;
                    _saveTimer.Start();
                }
            }
            UpdateLayoutMode();
            if (result is not null) SetNotice(result);
        }
    }

    private void ShowMaintenance(string message, bool showRestoreButton)
    {
        MaintenanceText.Text = message;
        RecoveryButton.Visibility = showRestoreButton ? Visibility.Visible : Visibility.Collapsed;
        MaintenancePane.Visibility = Visibility.Visible;
        WritingActions.IsHitTestVisible = showRestoreButton;
        Breadcrumb.IsHitTestVisible = showRestoreButton;
    }
}

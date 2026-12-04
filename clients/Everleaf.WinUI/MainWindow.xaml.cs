using Everleaf.Client;
using Everleaf.Core.Domain;
using Everleaf.Core.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Everleaf;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private WorkspaceEditor? _chapter;
    private WorkspaceAutosave? _autosave;
    private bool _opening;
    private bool _closing;
    private bool _readyToClose;
    private bool _exporting;

    public MainWindow() : this(false) { }

    internal MainWindow(bool inputLab)
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "everleaf.ico"));
        _lab = inputLab;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.Resize(new SizeInt32(1120, 800));
        if (inputLab)
        {
            Title = "青笺 · Everleaf · 原生编辑试验";
            ChapterTitle.Text = "原生输入试验";
            HeaderWordCount.Visibility = Visibility.Collapsed;
            WritingActions.Visibility = Visibility.Collapsed;
            LabActions.Visibility = Visibility.Visible;
            ShelfButton.Visibility = BookSeparator.Visibility = BookLabel.Visibility = Visibility.Collapsed;
            ChapterSeparator.Visibility = ChapterCrumb.Visibility = Visibility.Collapsed;
            BriefStrip.Visibility = Visibility.Collapsed;
            SetNotice("试验内容只保留在本次窗口。");
            Editor.IsEnabled = true;
            Editor.DiagnosticsChanged += message => Status.Text = message;
            return;
        }
        _opening = true;
        ((FrameworkElement)Content).Loaded += OpenOnLoad;
        Editor.ChapterEdited += ChapterEdited;
        Editor.EditRejected += SetNotice;
        Editor.CheckpointRequested += RequestCheckpoint;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
                DispatcherQueue.TryEnqueue(() => { Editor.DrainCommittedInput(); RequestCheckpoint(); });
        };
        AppWindow.Closing += OnClosing;
        _saveTimer.Tick += async (_, _) =>
        {
            if (!_closing && !_navigating && !_restoring && _autosave is { } autosave) await autosave.SaveIfDueAsync();
            if (!_restoring && _progressDate != DateOnly.FromDateTime(DateTime.Today)) RefreshProgress();
            CheckScheduledBackup();
        };
        Closed += (_, _) =>
        {
            _saveTimer.Stop();
            _autosave?.Dispose();
            _service?.Dispose();
        };
    }

    private async void OpenOnLoad(object sender, RoutedEventArgs args)
    {
        ((FrameworkElement)Content).Loaded -= OpenOnLoad;
        try
        {
            _directory = Environment.GetEnvironmentVariable("EVERLEAF_DATA_DIRECTORY");
            if (string.IsNullOrWhiteSpace(_directory))
                _directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Everleaf");
            InitializeDataDirectory();
            LoadAppearance();
            await OpenDataAsync();
            _saveTimer.Start();
        }
        catch (Exception error)
        {
            Status.Text = "打开失败";
            if (_service is null && _directory is not null)
                ShowMaintenance($"无法打开数据库。\n{error.Message}", showRestoreButton: true);
            else SetNotice(error.Message);
        }
        finally { _opening = false; UpdateLayoutMode(); }
    }

    private void ChapterEdited()
    {
        _autosave?.MarkEdited();
        RefreshCounts();
        if (_outlineOpen) RefreshComments();
    }

    private void RefreshCounts()
    {
        if (_chapter is null) return;
        var words = 0;
        var characters = 0;
        foreach (var paragraph in _chapter.Content.Paragraphs.Where(paragraph => paragraph.Kind.CountsAsBody()))
        {
            var counts = WordCounter.Count(paragraph.Text);
            words += counts.Words;
            characters += counts.Characters;
        }
        var label = _display.ExcludePunctuation ? $"{characters:N0} 字符（不含标点）" : $"{words:N0} 字（含标点）";
        Counts.Content = label;
        HeaderWordCount.Text = $"本章 {label}";
    }

    private void ShowSaveStatus()
    {
        Status.Text = _autosave?.Status switch
        {
            SaveStatus.Pending => "待保存",
            SaveStatus.Saving => "正在保存…",
            SaveStatus.Failed => "保存失败 · 稿件仍在窗口中",
            _ => "已保存"
        };
        UpdateSaveDot();
        if (_autosave?.Error is { } error) SetNotice(error.Message);
        else if (Status.Text == "已保存") SetNotice(null);
        if (_autosave?.Status == SaveStatus.Saved) RefreshProgress();
    }

    private void UpdateSaveDot() => SaveDot.Visibility = Status.Text == "已保存" ? Visibility.Visible : Visibility.Collapsed;

    private async void RequestCheckpoint()
    {
        if (!_closing && !_navigating && !_restoring && _autosave is { } autosave) await autosave.FlushAsync();
    }

    private async void Save_Click(object sender, RoutedEventArgs args)
    {
        await NavigateAsync(_ => Task.CompletedTask);
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_readyToClose) return;
        if (_opening || _navigating || _exporting || _closing || _restoring || _applyingSettings)
        {
            args.Cancel = true;
            return;
        }
        if (!Editor.DrainCommittedInput())
        {
            args.Cancel = true;
            SetNotice("请先确认或取消输入法候选，再关闭窗口。");
            return;
        }
        var exitBackup = _service is { IsReadOnly: false } && _automaticBackups is not null;
        if (_autosave?.IsDirty != true && !HasOutlineDraft && !CanRecordCloseout && !exitBackup) return;
        // Closing 不支持延迟取消。先取消这次关闭，只在事务成功后重新关闭。
        args.Cancel = true;
        _closing = true;
        Editor.IsEnabled = false;
        SummaryInput.IsEnabled = false;
        BeatsInput.IsEnabled = false;
        SaveButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        try
        {
            if (_autosave is { } autosave && !await autosave.FlushAsync())
                throw new InvalidOperationException(autosave.Error?.Message ?? "正文保存失败。");
            await SaveOutlineDraftAsync();
            if (CanRecordCloseout) await RecordMilestoneAsync(Milestone.Closeout);
            if (exitBackup)
            {
                await Task.WhenAll(_scheduledBackup ?? Task.CompletedTask, _manualBackup ?? Task.CompletedTask);
                await RunAutomaticBackupAsync(_service!, atExit: true);
            }
            _readyToClose = true;
            DispatcherQueue.TryEnqueue(Close);
        }
        catch (Exception error)
        {
            _closing = false;
            Editor.IsEnabled = !IsSettings && !IsShelf && _chapter is not null;
            SummaryInput.IsEnabled = _opened?.IsReadOnly == false;
            BeatsInput.IsEnabled = SummaryInput.IsEnabled;
            UpdateLayoutMode();
            SetNotice($"稿件仍在当前窗口。请重试保存或导出 TXT。\n{error.Message}");
            if (Editor.IsEnabled && !_outlineOpen) Editor.FocusInput();
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        if (_navigating || _exporting || _restoring || _closing || _chapter is null) return;
        if (!Editor.DrainCommittedInput())
        {
            SetNotice("请先确认或取消输入法候选，再导出。");
            return;
        }
        var manuscript = _chapter.Content.ExportText;
        _exporting = true;
        ExportButton.IsEnabled = false;
        Editor.IsEnabled = false;
        try
        {
            var file = await SelectOutputAsync("Everleaf 稿件", "纯文本", ".txt");
            if (file is not null)
            {
                string? checkpointError = null;
                if (_service?.IsReadOnly == false && _opened is not null)
                {
                    try
                    {
                        if (_autosave is { } autosave && !await autosave.FlushAsync())
                            throw new InvalidOperationException(autosave.Error?.Message ?? "正文保存失败。");
                        await SaveOutlineDraftAsync();
                        await RecordMilestoneAsync(Milestone.BeforeExport);
                    }
                    catch (Exception error) { checkpointError = error.Message; }
                }
                // TXT 也是保存失败时的取稿入口。版本写入失败依然保留这次导出的内存稿。
                var path = file.Path;
                await Task.Run(() => WriteExportFile(path, output => WriteExportText(output, manuscript)));
                SetNotice(checkpointError is null ? "已导出 TXT。" : $"已导出窗口中的 TXT。导出前版本未保存。{checkpointError}");
            }
        }
        catch (Exception error) { SetNotice($"导出失败。{error.Message}"); }
        finally
        {
            _exporting = false;
            ExportButton.IsEnabled = true;
            Editor.IsEnabled = !IsShelf && _chapter is not null;
        }
    }

    private void SetNotice(string? message)
    {
        Notice.Text = message ?? "";
        Notice.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShortSample_Click(object sender, RoutedEventArgs e) => Editor.LoadSample(false);
    private void LongSample_Click(object sender, RoutedEventArgs e) => Editor.LoadSample(true);
    private void ShowInputProxy_Click(object sender, RoutedEventArgs e) => Editor.ToggleInputProxyPreview();
}

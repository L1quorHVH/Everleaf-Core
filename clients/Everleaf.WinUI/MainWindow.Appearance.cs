using System.Text.Json;
using Everleaf.Editor;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;

namespace Everleaf;

public sealed partial class MainWindow
{
    private string? _directory;
    private DisplayPreferences _display = new();
    private readonly SemaphoreSlim _displaySaveGate = new(1, 1);
    private readonly UISettings _windowsColors = new();
    private ThemePalette _palette = ThemePalette.InkNight;
    private ContentDialog? _openDialog;
    private EditorHost? _historyViewer;
    private bool _listeningForSystemColors;
    private bool _focusMode;
    private bool? _navigationOverride;

    private void LoadAppearance()
    {
        var settings = Path.Combine(_directory!, "display.json");
        try
        {
            if (File.Exists(settings))
                _display = DisplayPreferences.Read(File.ReadAllText(settings));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine(error.Message);
        }
        var dispatcher = DispatcherQueue;
        void OnSystemColorsChanged(UISettings sender, object args)
        {
            // Windows 可能在后台线程通知配色变化。所有 XAML 和画布更新都回到窗口线程。
            dispatcher.TryEnqueue(() =>
            {
                if (_listeningForSystemColors && _display.Theme is not (ThemeChoice.InkNight or ThemeChoice.PaperWhite))
                    ApplyAppearance();
            });
        }
        _windowsColors.ColorValuesChanged += OnSystemColorsChanged;
        _listeningForSystemColors = true;
        Closed += (_, _) =>
        {
            _listeningForSystemColors = false;
            _windowsColors.ColorValuesChanged -= OnSystemColorsChanged;
        };
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        var systemIsDark = ThemePalette.IsLight(_windowsColors.GetColorValue(UIColorType.Foreground));
        var dark = _display.IsDark(systemIsDark);
        _palette = _display.Theme switch
        {
            ThemeChoice.InkNight => ThemePalette.InkNight,
            ThemeChoice.PaperWhite => ThemePalette.PaperWhite,
            _ => ThemePalette.System(dark, _windowsColors.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark2))
        };
        _palette.ApplyBrushes(Microsoft.UI.Xaml.Application.Current.Resources);
        SettingsAmbientTop.Color = _palette.Chrome;
        SettingsAmbientBottom.Color = _palette.Shell;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        if (_openDialog is { } dialog) dialog.RequestedTheme = Root.RequestedTheme;
        Editor.SetAppearance(_palette, _display.FontSize);
        _historyViewer?.SetAppearance(_palette, _display.FontSize);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.ButtonForegroundColor = _palette.Ink;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = _palette.Quiet;
            AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }
    }

    private async void Counts_Click(object sender, RoutedEventArgs e)
    {
        if (_chapter is null || _directory is null || _closing || _restoring) return;
        _display = _display with { ExcludePunctuation = !_display.ExcludePunctuation };
        RefreshCounts();
        try { await SaveAppearanceAsync(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetNotice($"无法保存字数显示偏好。{error.Message}");
        }
    }

    private async Task SaveAppearanceAsync()
    {
        // 同一份显示设置可能由多个入口更新。等待前一次落盘后再读取当前选择。
        await _displaySaveGate.WaitAsync();
        try
        {
            var path = Path.Combine(_directory!, "display.json");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(_display));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        finally { _displaySaveGate.Release(); }
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutMode();
    private void UpdateLayoutMode()
    {
        if (CaptionSpace is null || SaveIndicator is null || ShelfStats is null || Root is null) return;
        if (AppWindowTitleBar.IsCustomizationSupported())
            CaptionSpace.Width = new GridLength(AppWindow.TitleBar.RightInset / (Root.XamlRoot?.RasterizationScale ?? 1));
        if (_lab) return;
        var shelf = IsShelf;
        var settings = IsSettings;
        var canWrite = _service?.IsReadOnly == false;
        var width = Root.ActualWidth;
        var wideNav = width >= 1032;
        var navigationWidth = Math.Min(width >= 1348 ? 264 : 240, Math.Max(0, width - 36));
        var outline = !_focusMode && !shelf && _outlineOpen && _opened is not null;
        var nav = !_focusMode && !shelf && _outline is not null && (!outline || wideNav) && (_navigationOverride ?? wideNav);
        var inlineOutline = outline && width >= 1348;
        NavPane.Visibility = nav ? Visibility.Visible : Visibility.Collapsed;
        NavPane.Width = navigationWidth;
        NavSpace.Width = new GridLength(nav && wideNav ? navigationWidth : 0);
        Grid.SetColumnSpan(NavPane, wideNav ? 1 : 3);
        OutlinePane.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        OutlinePane.Width = Math.Min(292, Math.Max(0, width - (inlineOutline ? 0 : 32)));
        OutlineSpace.Width = new GridLength(inlineOutline ? 292 : 0);
        Grid.SetColumn(OutlinePane, inlineOutline ? 2 : 0);
        Grid.SetColumnSpan(OutlinePane, inlineOutline ? 1 : 3);
        BriefStrip.Visibility = !_focusMode && _opened is not null ? Visibility.Visible : Visibility.Collapsed;
        HeaderWordCount.Visibility = !_focusMode && _opened is not null ? Visibility.Visible : Visibility.Collapsed;
        ChapterTitle.Opacity = _focusMode ? 0.55 : 1;
        Editor.SetImmersive(_focusMode);
        OutlineButton.Content = outline ? "收起章纲" : "展开章纲";
        DirectoryOutlineButton.Visibility = _opened is null ? Visibility.Collapsed : Visibility.Visible;
        StatusBar.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        WritingActions.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        ShelfButton.Visibility = settings || shelf || _focusMode ? Visibility.Collapsed : Visibility.Visible;
        ShelfButton.IsEnabled = _service is not null;
        var showBook = !settings && !shelf && !_focusMode && _outline is not null && width >= 660;
        var showChapter = showBook && _opened is not null && width >= 880;
        BookLabel.Visibility = BookSeparator.Visibility = showBook ? Visibility.Visible : Visibility.Collapsed;
        ChapterCrumb.Visibility = ChapterSeparator.Visibility = showChapter ? Visibility.Visible : Visibility.Collapsed;
        BrandLabel.Visibility = settings || shelf || _outline is null || _focusMode ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.IsEnabled = _outline is not null;
        SearchButton.Visibility = shelf || _focusMode || width < 530 ? Visibility.Collapsed : Visibility.Visible;
        NavigationButton.Visibility = shelf || _focusMode ? Visibility.Collapsed : Visibility.Visible;
        NavigationButton.IsEnabled = _outline is not null;
        NavigationButton.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[nav ? "ActiveIconButton" : "IconButton"];
        FocusButton.Visibility = shelf || _opened is null ? Visibility.Collapsed : Visibility.Visible;
        FocusDivider.Visibility = FocusButton.Visibility;
        FocusGlyph.Glyph = _focusMode ? "\uE73F" : "\uE740";
        var focusLabel = _focusMode ? "退出沉浸" : "沉浸写作";
        AutomationProperties.SetName(FocusButton, focusLabel);
        ToolTipService.SetToolTip(FocusButton, focusLabel + " (Ctrl+Shift+F)");
        ManuscriptButton.Visibility = shelf || _focusMode || _outline is null ? Visibility.Collapsed : Visibility.Visible;
        MarkDoneAction.IsEnabled = canWrite && _opened is not null;
        CloseoutAction.IsEnabled = MarkDoneAction.IsEnabled;
        SaveButton.IsEnabled = _autosave is not null && !_closing;
        ExportButton.Visibility = _focusMode ? Visibility.Collapsed : Visibility.Visible;
        ExportButton.IsEnabled = _service is not null && !_exporting && !_closing && !_restoring;
        ExportChapterAction.IsEnabled = !shelf && _chapter is not null;
        ExportBookTextAction.IsEnabled = !shelf && _outline is not null;
        ExportBookDocxAction.IsEnabled = ExportBookTextAction.IsEnabled;
        BackupButton.Visibility = _focusMode || _service?.IsReadOnly == true ? Visibility.Collapsed : Visibility.Visible;
        BackupButton.IsEnabled = HasBackupAccess && !_restoring && !_closing;
        ManualBackupAction.IsEnabled = canWrite;
        BackupSettingsAction.IsEnabled = canWrite;
        SettingsButton.Visibility = _focusMode ? Visibility.Collapsed : Visibility.Visible;
        NewBookButton.IsEnabled = canWrite;
        NewSeriesButton.IsEnabled = canWrite;
        NewVolumeButton.IsEnabled = canWrite;
        NewChapterButton.IsEnabled = canWrite;
        RenameEntryButton.IsEnabled = canWrite;
        var wideShelf = width >= 900;
        if (wideShelf && SeriesFilter.Visibility == Visibility.Visible) SeriesFilter.Flyout?.Hide();
        ShelfSidebar.Visibility = wideShelf ? Visibility.Visible : Visibility.Collapsed;
        SeriesFilter.Visibility = ShelfTrashNarrow.Visibility = wideShelf ? Visibility.Collapsed : Visibility.Visible;
        ShelfBackup.Visibility = HasBackupAccess ? Visibility.Visible : Visibility.Collapsed;
        ShelfStats.Visibility = shelf ? Visibility.Visible : Visibility.Collapsed;
        SaveOutlineButton.IsEnabled = _opened?.IsReadOnly == false;
        SummaryInput.IsReadOnly = !SaveOutlineButton.IsEnabled;
        BeatsInput.IsReadOnly = SummaryInput.IsReadOnly;
        Progress.Visibility = shelf || _focusMode || width < 720 ? Visibility.Collapsed : Visibility.Visible;
        Counts.Visibility = shelf || _focusMode || _chapter is null || width < 420 ? Visibility.Collapsed : Visibility.Visible;
        SaveIndicator.Visibility = shelf ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Navigation_Click(object sender, RoutedEventArgs e)
    {
        _navigationOverride = NavPane.Visibility != Visibility.Visible;
        if (_navigationOverride == true && Root.ActualWidth < 1032) _outlineOpen = false;
        UpdateLayoutMode();
    }

    private void Outline_Click(object sender, RoutedEventArgs e)
    {
        if (!CanToggleOutline) return;
        SetOutlineOpen(!_outlineOpen);
        if (!_outlineOpen) Editor.FocusInput();
    }

    private bool CanToggleOutline => !_lab && !_navigating && !_focusMode && !IsSettings && !IsShelf && _opened is not null && !Editor.IsComposing;

    private void SetOutlineOpen(bool open)
    {
        _outlineOpen = open;
        if (_outlineOpen) RefreshComments();
        UpdateLayoutMode();
    }

    private void OutlineShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanToggleOutline) return;
        args.Handled = true;
        SetOutlineOpen(!_outlineOpen);
        if (!_outlineOpen) Editor.FocusInput();
    }

    private void Focus_Click(object sender, RoutedEventArgs e) => ToggleFocusMode();
    private void ToggleFocusMode()
    {
        if (_lab || _navigating || IsSettings || IsShelf || _opened is null || Editor.IsComposing) return;
        _focusMode = !_focusMode;
        UpdateLayoutMode();
        Editor.FocusInput();
    }

    private void FocusShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (_lab || _navigating || IsSettings || IsShelf || _opened is null || Editor.IsComposing) return;
        ToggleFocusMode();
        e.Handled = true;
    }

    private async void EscapeShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (_lab || _navigating || Editor.IsComposing) return;
        if (_openChoiceFlyout is { } flyout) { e.Handled = true; flyout.Hide(); return; }
        if (IsSettings) { e.Handled = true; CloseSettings(); return; }
        if (_focusMode) { e.Handled = true; ToggleFocusMode(); }
        else if (IsShelf && _outline is { } outline) { e.Handled = true; await NavigateAsync(_ => LoadWriterAsync(outline.Id)); }
        else if (_outlineOpen) { e.Handled = true; SetOutlineOpen(false); Editor.FocusInput(); }
    }
}

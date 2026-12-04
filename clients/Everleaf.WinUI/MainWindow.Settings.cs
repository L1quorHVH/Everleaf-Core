using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Everleaf;

public sealed partial class MainWindow
{
    private static readonly (ThemeChoice Choice, string Label, string Detail)[] Themes =
    [
        (ThemeChoice.InkNight, "墨夜", "暖暗色"), (ThemeChoice.PaperWhite, "纸白", "暖浅色"),
        (ThemeChoice.SystemDark, "黑夜", "系统深色"), (ThemeChoice.SystemLight, "白昼", "系统浅色"),
        (ThemeChoice.FollowSystem, "跟随系统", "")
    ];

    private bool _settingsFromShelf;
    private Func<Task>? _applySettings;
    private bool _applyingSettings;
    private Flyout? _openChoiceFlyout;
    private bool IsSettings => SettingsPage?.Visibility == Visibility.Visible;

    private async void Settings_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private Task ShowSettingsAsync(bool openBackup = false) => NavigateAsync(async _ =>
    {
        var theme = _display.Theme;
        var excludePunctuation = _display.ExcludePunctuation;
        var themeButton = SettingsChoiceButton("主题");
        var countButton = SettingsChoiceButton("章内字数");
        void SetThemeChoice()
        {
            var selected = Array.FindIndex(Themes, option => option.Choice == theme);
            SetChoiceFlyout(themeButton, Themes[selected].Label,
                Themes.Select((option, index) => new ChoiceMenuItem(option.Label, option.Detail, index == selected)).ToArray(),
                index => { theme = Themes[index].Choice; SettingsNotice.Text = ""; SetThemeChoice(); });
        }
        void SetCountChoice()
        {
            SetChoiceFlyout(countButton, excludePunctuation ? "不含标点" : "含标点",
                [new("含标点", "", !excludePunctuation), new("不含标点", "", excludePunctuation)],
                index => { excludePunctuation = index == 1; SettingsNotice.Text = ""; SetCountChoice(); });
        }
        SetThemeChoice();
        SetCountChoice();

        var fontSize = new NumberBox
        {
            Minimum = 15, Maximum = 32, Value = _display.FontSize, Width = 122,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["PanelBrush"],
            BorderBrush = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["RuleBrush"],
            Foreground = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["InkBrush"]
        };
        fontSize.ValueChanged += (_, _) => SettingsNotice.Text = "";
        AutomationProperties.SetName(fontSize, "正文字号");
        var appearance = CreateSettingsGroup("外观",
            CreateSettingsRow("\uE790", "主题", "", themeButton),
            CreateSettingsRow("\uE8D2", "正文字号", "用于稿纸屏幕显示", fontSize));
        var writing = CreateSettingsGroup("写作",
            CreateSettingsRow("\uE8FD", "章内字数", "应用于章首和状态栏", countButton));

        var backups = HasBackupAccess ? _automaticBackups : null;
        string? currentMirror = null;
        var mirrorStatus = backups is null ? "当前数据目录为只读" : "仅本机备份";
        var mirrorCanChange = backups is not null;
        if (backups is not null)
        {
            try { currentMirror = await Task.Run(backups.ReadMirrorDirectory); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                mirrorStatus = $"无法读取备份设置。{error.Message}";
                mirrorCanChange = false;
            }
        }

        var mirror = currentMirror;
        var choose = new Button { Content = "选择目录…", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["ChoiceButton"], IsEnabled = mirrorCanChange };
        var clear = new Button { Content = "取消镜像", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["GhostButton"] };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { choose, clear } };
        var mirrorDetails = new TextBlock { IsTextSelectionEnabled = true };
        void ShowMirror()
        {
            mirrorDetails.Text = mirror ?? mirrorStatus;
            clear.IsEnabled = mirrorCanChange && mirror is not null;
        }
        choose.Click += async (_, _) =>
        {
            try
            {
                if (await SelectFolderAsync() is { } folder)
                {
                    mirror = folder.Path;
                        SettingsNotice.Text = "";
                    ShowMirror();
                }
            }
            catch (Exception error) { SettingsNotice.Text = $"无法选择镜像目录。{error.Message}"; }
        };
        clear.Click += (_, _) => { mirror = null; SettingsNotice.Text = ""; ShowMirror(); };
        ShowMirror();
        var backup = CreateSettingsGroup("备份", CreateSettingsRow("\uE896", "镜像目录", mirrorDetails, actions));

        _applySettings = async () =>
        {
            var size = double.IsNaN(fontSize.Value) ? _display.FontSize : (int)Math.Round(fontSize.Value);
            var display = new DisplayPreferences(theme, Math.Clamp(size, 15, 32), excludePunctuation);
            var desiredMirror = mirror;
            if (backups is not null && !string.Equals(currentMirror, desiredMirror, StringComparison.OrdinalIgnoreCase))
            {
                await Task.Run(() => backups.SetMirror(desiredMirror));
                currentMirror = desiredMirror;
                _nextBackupCheck = DateTime.MinValue;
            }

            if (display == _display) return;
            var previous = _display;
            _display = display;
            try { await SaveAppearanceAsync(); }
            catch { _display = previous; throw; }
            ApplyAppearance();
            RefreshCounts();
        };

        _settingsFromShelf = IsShelf;
        SettingsNotice.Text = "";
        SettingsGroups.Children.Clear();
        SettingsGroups.Children.Add(appearance);
        SettingsGroups.Children.Add(writing);
        SettingsGroups.Children.Add(backup);
        if (openBackup) backup.Loaded += (_, _) => backup.StartBringIntoView();
        ShelfPage.Visibility = Visibility.Collapsed;
        WriterPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        SettingsScroll.ChangeView(0, 0, null, disableAnimation: true);
        SettingsBackButton.Focus(FocusState.Programmatic);
    });

    private async void SettingsApply_Click(object sender, RoutedEventArgs e)
    {
        if (!IsSettings || _closing || _applyingSettings || _applySettings is null) return;
        _applyingSettings = true;
        SettingsGroups.IsHitTestVisible = false;
        SettingsApplyButton.IsEnabled = SettingsBackButton.IsEnabled = false;
        try
        {
            await _applySettings();
            SettingsNotice.Text = "设置已保存";
        }
        catch (Exception error) { SettingsNotice.Text = $"无法保存设置。{error.Message}"; }
        finally
        {
            _applyingSettings = false;
            SettingsGroups.IsHitTestVisible = true;
            SettingsApplyButton.IsEnabled = SettingsBackButton.IsEnabled = true;
        }
    }

    private void SettingsBack_Click(object sender, RoutedEventArgs e) => CloseSettings();

    private void CloseSettings()
    {
        if (!IsSettings || _closing || _applyingSettings) return;
        SettingsPage.Visibility = Visibility.Collapsed;
        _applySettings = null;
        SettingsGroups.Children.Clear();
        ShelfPage.Visibility = _settingsFromShelf ? Visibility.Visible : Visibility.Collapsed;
        WriterPage.Visibility = _settingsFromShelf ? Visibility.Collapsed : Visibility.Visible;
        Editor.IsEnabled = !_settingsFromShelf && _chapter is not null;
        UpdateLayoutMode();
        if (Editor.IsEnabled && !_outlineOpen) Editor.FocusInput();
        else SettingsButton.Focus(FocusState.Programmatic);
    }

    private static Button SettingsChoiceButton(string name)
    {
        var button = new Button { MinWidth = 128, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["ChoiceButton"] };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static StackPanel CreateSettingsGroup(string title, params UIElement[] rows)
    {
        var heading = new TextBlock
        {
            Text = title, FontSize = 15, Margin = new Thickness(2, 0, 0, 2),
            FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 },
            Foreground = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["InkBrush"]
        };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var group = new StackPanel { Spacing = 6 };
        group.Children.Add(heading);
        foreach (var row in rows) group.Children.Add(row);
        return group;
    }

    private static Border CreateSettingsRow(string glyph, string title, string details, FrameworkElement action) =>
        CreateSettingsRow(glyph, title, new TextBlock { Text = details, Visibility = details.Length == 0 ? Visibility.Collapsed : Visibility.Visible }, action);

    private static Border CreateSettingsRow(string glyph, string title, TextBlock details, FrameworkElement action)
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var ink = (Brush)resources["InkBrush"];
        var quiet = (Brush)resources["QuietBrush"];
        var rule = (Brush)resources["RuleBrush"];
        details.Foreground = quiet;
        details.FontSize = 12;
        details.TextWrapping = TextWrapping.Wrap;
        var label = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontSize = 14, Foreground = ink, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(details);

        var icon = new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = quiet };
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.Children.Add(icon);
        row.Children.Add(label);
        row.Children.Add(action);
        action.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        void Arrange(bool compact)
        {
            Grid.SetRow(action, compact ? 1 : 0);
            Grid.SetColumn(action, compact ? 1 : 2);
        }
        Arrange(compact: false);
        row.SizeChanged += (_, args) => Arrange(args.NewSize.Width < 480);

        return new Border
        {
            MinHeight = 58, Padding = new Thickness(14, 10, 14, 10), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Child = row, BorderBrush = rule, Background = (Brush)resources["SettingsGlassBrush"]
        };
    }
}

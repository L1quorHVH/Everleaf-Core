using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System.Text.Json;
using Everleaf.Application;
using Everleaf.Hosting;
using Everleaf.Core.Domain;

namespace Everleaf.Studio;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime(args);
}

public sealed partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new StudioWindow(desktop.Args ?? []);
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed record WritingPosition(int Caret, double ScrollY);

internal sealed record Preferences
{
    public string Theme { get; set; } = "暖纸";
    public double Zoom { get; set; } = 100;
    public double Spacing { get; set; } = 2.02;
    public bool Sans { get; set; }
    public bool ShowNetLoss { get; set; }
    public bool UseWritingBars { get; set; }
    public int Goal { get; set; } = 2000;
    public int BackupDays { get; set; } = 30;
    public int BackupMinutes { get; set; } = 15;
    public Dictionary<string, BeatLink> BeatLinks { get; set; } = new();
    public Dictionary<string, ReviewStyle> Notes { get; set; } = new();
    public Dictionary<string, QuoteHint> Quotes { get; set; } = new();
    public string? LastBook { get; set; }
    public Dictionary<string, string> Chapters { get; set; } = new();
    public Dictionary<string, int> Covers { get; set; } = new();
    public Dictionary<string, WritingPosition> Positions { get; set; } = new();

    public static Preferences Load(string path)
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }

    public void Save(string path)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}

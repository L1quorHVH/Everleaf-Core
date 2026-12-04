using Microsoft.UI.Xaml;

namespace Everleaf;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var inputLab = Environment.GetCommandLineArgs().Contains("--input-lab", StringComparer.Ordinal);
        _window = new MainWindow(inputLab);
        _window.Activate();
    }
}

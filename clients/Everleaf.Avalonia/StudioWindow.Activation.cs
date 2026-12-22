using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Everleaf.Studio;

internal sealed partial class StudioWindow
{
    private string ActivationName()
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "everleaf-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32];
    }

    // The directory lease is authoritative. A notification only brings its owner to the foreground.
    private async Task<bool> RequestActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", ActivationName(), PipeDirection.In,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            var ack = new byte[1];
            return await pipe.ReadAsync(ack, timeout.Token) == 1 && ack[0] == 1;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or PlatformNotSupportedException)
        { return false; }
    }

    private void StartActivation()
    {
        var lifetime = new CancellationTokenSource();
        Closed += (_, _) => lifetime.Cancel();
        var name = ActivationName();
        _ = Listen();
        async Task Listen()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    await using var server = new NamedPipeServerStream(name, PipeDirection.Out, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(lifetime.Token);
                    if (closing || closed) return;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                        Activate();
                        OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible)?.Activate();
                    });
                    try { await server.WriteAsync(new byte[] { 1 }, lifetime.Token); }
                    catch (IOException) { /* The duplicate process may have closed. */ }
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // A platform without local pipes still has the exclusive SQLite directory lease.
            }
        }
    }
}

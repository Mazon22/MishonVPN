using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace VpnClient.App.Services;

public sealed class AvaloniaClipboardService : IClipboardService
{
    public async Task SetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
            || desktop.MainWindow?.Clipboard is null)
        {
            throw new InvalidOperationException(
                "Clipboard access is not available because the main window is not ready.");
        }

        await desktop.MainWindow.Clipboard.SetTextAsync(text);
    }
}

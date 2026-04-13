using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using VpnClient.App.DependencyInjection;
using VpnClient.App.ViewModels;
using VpnClient.Core.Interfaces;

namespace VpnClient.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = ServiceRegistry.Current.GetRequiredService<Views.MainWindow>();
            var viewModel = ServiceRegistry.Current.GetRequiredService<MainWindowViewModel>();
            var settingsService = ServiceRegistry.Current.GetService<ISettingsService>();

            desktop.MainWindow = mainWindow;

            // Restore settings, profile, and window dimensions before the user interacts.
            // Since this is async void, the window is visible but the UI updates reactively
            // as properties change via data binding.
            if (settingsService is not null)
            {
                try
                {
                    await viewModel.InitializeFromSettingsAsync();

                    var settings = await settingsService.LoadAsync();
                    if (settings.WindowWidth is { } w && w >= 980)
                    {
                        mainWindow.Width = w;
                    }
                    if (settings.WindowHeight is { } h && h >= 700)
                    {
                        mainWindow.Height = h;
                    }

                    // Save window size on resize (fire-and-forget, best-effort).
                    mainWindow.SizeChanged += (_, _) =>
                    {
                        if (mainWindow.WindowState == Avalonia.Controls.WindowState.Normal)
                        {
                            _ = SaveWindowSizeAsync(mainWindow, settingsService);
                        }
                    };
                }
                catch (Exception ex)
                {
                    // Best-effort: log to console but don't crash the app.
                    System.Diagnostics.Debug.WriteLine(
                        $"[App] Failed to initialize settings: {ex.Message}");
                }
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task SaveWindowSizeAsync(
        Window window,
        ISettingsService settingsService)
    {
        try
        {
            var settings = await settingsService.LoadAsync();
            settings = settings with
            {
                WindowWidth = window.Width,
                WindowHeight = window.Height
            };
            await settingsService.SaveAsync(settings);
        }
        catch
        {
            // Best-effort — don't crash on resize.
        }
    }
}

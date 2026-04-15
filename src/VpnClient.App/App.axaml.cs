using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using VpnClient.App.DependencyInjection;
using VpnClient.App.Services;
using VpnClient.App.ViewModels;
using VpnClient.Core.Interfaces;

namespace VpnClient.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktopLifetime;
    private Views.MainWindow? _mainWindow;
    private MainWindowViewModel? _mainWindowViewModel;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showWindowMenuItem;
    private NativeMenuItem? _connectMenuItem;
    private NativeMenuItem? _disconnectMenuItem;
    private NativeMenuItem? _fullDisconnectMenuItem;
    private NativeMenuItem? _exitMenuItem;
    private bool _allowExplicitExit;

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
            var startupRecoveryService = ServiceRegistry.Current.GetService<IStartupRecoveryService>();
            var singleInstanceManager = ServiceRegistry.Current.GetService<SingleInstanceManager>();

            _desktopLifetime = desktop;
            _mainWindow = mainWindow;
            _mainWindowViewModel = viewModel;

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = mainWindow;
            singleInstanceManager?.RegisterShowWindowRequest(() =>
                Avalonia.Threading.Dispatcher.UIThread.Post(ShowMainWindow));
            ConfigureTray(mainWindow, viewModel);
            HookWindowLifecycle(mainWindow, viewModel, settingsService);

            // Restore settings, profile, and window dimensions before the user interacts.
            // Since this is async void, the window is visible but the UI updates reactively
            // as properties change via data binding.
            if (settingsService is not null)
            {
                try
                {
                    if (startupRecoveryService is not null)
                    {
                        var recoveryResult = await startupRecoveryService.RecoverAsync();
                        foreach (var log in recoveryResult.LogLines)
                        {
                            viewModel.LogLifecycleEvent(log);
                        }

                        viewModel.ApplyStartupRecoveryResult(recoveryResult);
                    }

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

    private void ConfigureTray(Window mainWindow, MainWindowViewModel viewModel)
    {
        var menu = new NativeMenu();

        _showWindowMenuItem = CreateMenuItem("Show window", (_, _) => ShowMainWindow());
        _connectMenuItem = CreateMenuItem("Connect", (_, _) => viewModel.ConnectCommand.Execute(null));
        _disconnectMenuItem = CreateMenuItem("Disconnect session", (_, _) => viewModel.DisconnectCommand.Execute(null));
        _fullDisconnectMenuItem = CreateMenuItem("Full disconnect and release network state", (_, _) => viewModel.FullDisconnectCommand.Execute(null));
        _exitMenuItem = CreateMenuItem("Exit application", async (_, _) => await ExitApplicationAsync());

        menu.Add(_showWindowMenuItem);
        menu.Add(_connectMenuItem);
        menu.Add(_disconnectMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_fullDisconnectMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exitMenuItem);

        _trayIcon = new TrayIcon
        {
            Icon = mainWindow.Icon,
            ToolTipText = BuildTrayToolTip(viewModel),
            IsVisible = true,
            Menu = menu
        };

        _trayIcon.Clicked += (_, _) => ShowMainWindow();

        var icons = new TrayIcons();
        icons.Add(_trayIcon);
        TrayIcon.SetIcons(this, icons);
        UpdateTrayPresentation();
    }

    private void HookWindowLifecycle(
        Window mainWindow,
        MainWindowViewModel viewModel,
        ISettingsService? settingsService)
    {
        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        mainWindow.Closing += OnMainWindowClosing;
        mainWindow.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.Property == Window.WindowStateProperty
                && mainWindow.WindowState == WindowState.Minimized)
            {
                viewModel.LogLifecycleEvent("[lifecycle] Main window minimized to the taskbar.");
            }
        };

        mainWindow.SizeChanged += (_, _) =>
        {
            if (settingsService is not null && mainWindow.WindowState == WindowState.Normal)
            {
                _ = SaveWindowSizeAsync(mainWindow, settingsService);
            }
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_mainWindowViewModel is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.StatusText):
            case nameof(MainWindowViewModel.IsConnectButtonEnabled):
            case nameof(MainWindowViewModel.IsDisconnectButtonEnabled):
            case nameof(MainWindowViewModel.SelectedConnectionModeText):
            case nameof(MainWindowViewModel.SavedProfileServer):
            case nameof(MainWindowViewModel.IsRunningInTray):
                UpdateTrayPresentation();
                break;
        }
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowExplicitExit || _mainWindowViewModel is null)
        {
            return;
        }

        e.Cancel = true;

        if (_mainWindowViewModel.ShouldHideToTrayOnClose)
        {
            HideWindowToTray(_mainWindowViewModel.HasActiveManagedSession
                ? "[lifecycle] Main window closed while VPN runtime is active. Mishon VPN is still running in the tray."
                : "[lifecycle] Main window closed. Mishon VPN is now managed from the tray.");
            return;
        }

        _ = ExitApplicationAsync();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null || _mainWindowViewModel is null)
        {
            return;
        }

        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _mainWindowViewModel.SetRunningInTray(false);
        UpdateTrayPresentation();
    }

    private void HideWindowToTray(string logMessage)
    {
        if (_mainWindow is null || _mainWindowViewModel is null)
        {
            return;
        }

        _mainWindowViewModel.LogLifecycleEvent(logMessage);
        _mainWindow.Hide();
        _mainWindowViewModel.SetRunningInTray(true);
        UpdateTrayPresentation();
    }

    private async Task ExitApplicationAsync()
    {
        if (_allowExplicitExit)
        {
            return;
        }

        _allowExplicitExit = true;

        try
        {
            if (_mainWindowViewModel is not null)
            {
                _mainWindowViewModel.LogLifecycleEvent(
                    _mainWindowViewModel.HasActiveManagedSession
                        ? "[lifecycle] Exit requested from the tray. Performing full disconnect first..."
                        : "[lifecycle] Exit requested from the tray.");

                await _mainWindowViewModel.PerformExitCleanupAsync();
                await _mainWindowViewModel.SaveCurrentSettingsAsync();
            }
        }
        finally
        {
            _trayIcon?.Dispose();
            _desktopLifetime?.Shutdown();
        }
    }

    private NativeMenuItem CreateMenuItem(string header, EventHandler onClick)
    {
        var menuItem = new NativeMenuItem
        {
            Header = header
        };

        menuItem.Click += onClick;
        return menuItem;
    }

    private void UpdateTrayPresentation()
    {
        if (_trayIcon is null || _mainWindowViewModel is null || _mainWindow is null)
        {
            return;
        }

        _trayIcon.ToolTipText = BuildTrayToolTip(_mainWindowViewModel);

        if (_showWindowMenuItem is not null)
        {
            _showWindowMenuItem.IsEnabled = !_mainWindow.IsVisible || _mainWindowViewModel.IsRunningInTray;
        }

        if (_connectMenuItem is not null)
        {
            _connectMenuItem.IsEnabled = _mainWindowViewModel.IsConnectButtonEnabled;
        }

        if (_disconnectMenuItem is not null)
        {
            _disconnectMenuItem.IsEnabled = _mainWindowViewModel.IsDisconnectButtonEnabled;
        }
    }

    private static string BuildTrayToolTip(MainWindowViewModel viewModel)
    {
        var server = string.IsNullOrWhiteSpace(viewModel.SavedProfileServer)
            ? "No server"
            : viewModel.SavedProfileServer;

        return $"Mishon VPN - {viewModel.StatusText} - {viewModel.SelectedConnectionModeText} - {server}";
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

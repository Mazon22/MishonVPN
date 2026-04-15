using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.App.Services;
using VpnClient.Core.Configuration;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty]
    private bool closeToTray = true;

    [ObservableProperty]
    private bool isRunningInTray;

    [ObservableProperty]
    private VpnConnectionMode selectedConnectionMode = VpnConnectionMode.Proxy;

    [ObservableProperty]
    private string startupRecoveryWarningText = string.Empty;

    [ObservableProperty]
    private bool startupRecoveryWarningRequiresAdministrator;

    [ObservableProperty]
    private bool isTunEnablePromptVisible;

    private VpnConnectionMode _lastStartedConnectionMode = VpnConnectionMode.Proxy;

    public string SelectedConnectionModeText =>
        SelectedConnectionMode == VpnConnectionMode.Tun ? "TUN mode" : "Proxy mode";

    public string LifecycleSummaryText => IsRunningInTray
        ? "Running in the system tray"
        : CloseToTray
            ? "Closing hides the app to the tray"
            : "Closing exits the app when disconnected";

    public bool IsProxyModeSelected
    {
        get => SelectedConnectionMode == VpnConnectionMode.Proxy;
        set
        {
            if (value && CanEditParameters)
            {
                IsTunEnablePromptVisible = false;
                SelectedConnectionMode = VpnConnectionMode.Proxy;
            }
        }
    }

    public bool IsTunModeSelected
    {
        get => SelectedConnectionMode == VpnConnectionMode.Tun;
        set
        {
            if (value && CanEditParameters)
            {
                if (ShouldPromptForTunEnable())
                {
                    ValidationError = string.Empty;
                    IsTunEnablePromptVisible = true;
                    OnPropertyChanged(nameof(IsTunModeSelected));
                    OnPropertyChanged(nameof(IsProxyModeSelected));
                    return;
                }

                IsTunEnablePromptVisible = false;
                SelectedConnectionMode = VpnConnectionMode.Tun;
            }
        }
    }

    public bool CanEditParameters => !HasActiveManagedSession;

    public bool CanEditSystemProxySetting =>
        CanEditParameters && IsSystemProxySupported && SelectedConnectionMode == VpnConnectionMode.Proxy;

    public bool IsTunElevationRequired
    {
        get
        {
            if (_tunModeService is null)
            {
                return false;
            }

            var status = _tunModeService.GetSupportStatus(ResolveRuntimeToolsDirectory());
            return SelectedConnectionMode == VpnConnectionMode.Tun && !status.IsElevated;
        }
    }

    public bool CanRestartAsAdministrator =>
        OperatingSystem.IsWindows() && IsTunElevationRequired && !string.IsNullOrWhiteSpace(Environment.ProcessPath);

    public bool HasStartupRecoveryWarning =>
        !string.IsNullOrWhiteSpace(StartupRecoveryWarningText);

    public bool HasTunEnablePrompt => IsTunEnablePromptVisible;

    public bool CanRestartToFinishStartupRecovery =>
        HasStartupRecoveryWarning
        && StartupRecoveryWarningRequiresAdministrator
        && OperatingSystem.IsWindows()
        && !string.IsNullOrWhiteSpace(Environment.ProcessPath);

    public bool ShouldHideToTrayOnClose =>
        ConnectionState != VpnConnectionState.Disconnected || CloseToTray;

    public bool HasActiveManagedSession =>
        ConnectionState is VpnConnectionState.Connecting or VpnConnectionState.Connected or VpnConnectionState.Disconnecting
        || _xrayRetainedForDiagnostics
        || _didAppEnableSystemProxy;

    public string TunModeStatusText
    {
        get
        {
            if (_tunModeService is null)
            {
                return "TUN mode service is unavailable in this build.";
            }

            var status = _tunModeService.GetSupportStatus(ResolveRuntimeToolsDirectory());
            if (status.IsReady)
            {
                return
                    $"TUN mode is ready.{Environment.NewLine}" +
                    $"Adapter: {status.AdapterName}{Environment.NewLine}" +
                    $"DNS: {VpnClient.Core.Configuration.XrayRuntimeDefaults.TunPrimaryDnsServer}, {VpnClient.Core.Configuration.XrayRuntimeDefaults.TunSecondaryDnsServer}";
            }

            return status.FailureReason ?? "TUN mode is not ready.";
        }
    }

    public string TunEnablePromptText =>
        "TUN mode requires Administrator rights on Windows to create routes and manage the Wintun adapter.\n\nRestart Mishon VPN as Administrator now?";

    public void SetRunningInTray(bool runningInTray)
    {
        if (IsRunningInTray == runningInTray)
        {
            return;
        }

        IsRunningInTray = runningInTray;
    }

    public void LogLifecycleEvent(string message)
    {
        AppendLog(message);
    }

    public void ApplyStartupRecoveryResult(StartupRecoveryResult result)
    {
        if (result.HasIncompleteTunCleanupWarning)
        {
            StartupRecoveryWarningText = result.IncompleteTunCleanupWarning
                ?? "Mishon VPN detected leftover TUN state that still requires Administrator rights to clean up.";
            StartupRecoveryWarningRequiresAdministrator = result.RequiresAdministratorForTunCleanup;
            return;
        }

        StartupRecoveryWarningText = string.Empty;
        StartupRecoveryWarningRequiresAdministrator = false;
    }

    public async Task PerformExitCleanupAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectCoreAsync(
            fullCleanup: true,
            originTag: "exit",
            cancellationToken);
    }

    [RelayCommand]
    private async Task FullDisconnectAsync()
    {
        await DisconnectCoreAsync(
            fullCleanup: true,
            originTag: "cleanup",
            CancellationToken.None);
    }

    private async Task DisconnectCoreAsync(
        bool fullCleanup,
        string originTag,
        CancellationToken cancellationToken)
    {
        if (_disposed && !string.Equals(originTag, "exit", StringComparison.Ordinal))
        {
            return;
        }

        var prefix = fullCleanup ? "[cleanup]" : "[disconnect]";
        ApplyConnectionState(VpnConnectionState.Disconnecting);
        IsConnectButtonEnabled = false;
        IsDisconnectButtonEnabled = false;

        AppendLog(fullCleanup
            ? $"{prefix} Full disconnect requested. Releasing app-owned network state..."
            : $"{prefix} Shutting down...");

        try
        {
            _connectCts?.Cancel();
            _connectCts?.Dispose();
            _connectCts = null;
            _xrayRetainedForDiagnostics = false;
            _activeTunAdapterName = null;
            _activeTunAdapterInterfaceIndex = null;

            StopConnectionMonitoring(resetSessionCounters: true);

            if (_xrayProcessService is not null)
            {
                AppendLog($"{prefix} Stopping xray process...");
                await _xrayProcessService.StopAsync(cancellationToken);
                AppendLog($"{prefix} xray stopped.");
            }

            await TryDisableSystemProxyAsync();

            if (_tunModeService is not null
                && (fullCleanup || _lastStartedConnectionMode == VpnConnectionMode.Tun || SelectedConnectionMode == VpnConnectionMode.Tun))
            {
                var tunCleanup = await _tunModeService.CleanupAsync(
                    profile: HasSavedProfile ? CurrentProfile : null,
                    cancellationToken: cancellationToken);
                foreach (var logLine in tunCleanup.LogLines)
                {
                    AppendLog(logLine);
                }

                if (!tunCleanup.IsSuccess && !string.IsNullOrWhiteSpace(tunCleanup.FailureReason))
                {
                    AppendLog($"[cleanup] WARNING: {tunCleanup.FailureReason}");
                }
            }

            _lastStartedConnectionMode = SelectedConnectionMode;
            ResetConnectionTelemetryDisplay();
            SetRunningInTray(false);

            ApplyConnectionState(VpnConnectionState.Disconnected);
            ValidationError = string.Empty;
            ApplyPendingParsedProfileIfAny();
            AppendLog(fullCleanup
                ? "[cleanup] Cleanup completed."
                : "[disconnect] Disconnected successfully.");
        }
        catch (Exception ex)
        {
            AppendLog($"{prefix} ERROR: {ex.Message}");
            ApplyConnectionState(VpnConnectionState.Error, fullCleanup ? "Cleanup error" : "Disconnect error");
            ValidationError = $"{(fullCleanup ? "Cleanup" : "Disconnect")} failed: {ex.Message}";
        }
        finally
        {
            UpdateButtonStates();
            OnPropertyChanged(nameof(HasActiveManagedSession));
            OnPropertyChanged(nameof(CanEditParameters));
            OnPropertyChanged(nameof(CanEditSystemProxySetting));
            OnPropertyChanged(nameof(CanUseGeneratedConfigTools));
            OnPropertyChanged(nameof(IsProxyModeSelected));
            OnPropertyChanged(nameof(IsTunModeSelected));
        }
    }

    private string ResolveRuntimeToolsDirectory()
    {
        return Path.Combine(AppContext.BaseDirectory, "runtime", "tools");
    }

    private async Task<bool> PrepareTunModeAsync(CancellationToken cancellationToken)
    {
        if (_tunModeService is null)
        {
            ValidationError = "TUN mode service is not available.";
            AppendLog("[tun] ERROR: TUN mode service is unavailable.");
            return false;
        }

        var supportStatus = _tunModeService.GetSupportStatus(ResolveRuntimeToolsDirectory());
        if (!supportStatus.IsReady)
        {
            ValidationError = supportStatus.FailureReason ?? "TUN mode is not ready on this system.";
            AppendLog($"[tun] ERROR: {ValidationError}");
            return false;
        }

        AppendLog($"[tun] Prerequisites satisfied. Using Wintun from {supportStatus.ExpectedWintunDllPath}.");
        var setupResult = await _tunModeService.EnableAsync(CurrentProfile, ResolveRuntimeToolsDirectory(), cancellationToken);

        foreach (var logLine in setupResult.LogLines)
        {
            AppendLog(logLine);
        }

        if (!setupResult.IsSuccess)
        {
            _activeTunAdapterName = null;
            _activeTunAdapterInterfaceIndex = null;
            ValidationError = setupResult.FailureReason ?? "TUN route setup failed.";
            return false;
        }

        _activeTunAdapterName = string.IsNullOrWhiteSpace(setupResult.AdapterName)
            ? XrayRuntimeDefaults.TunAdapterName
            : setupResult.AdapterName;
        _activeTunAdapterInterfaceIndex = setupResult.AdapterInterfaceIndex;

        AppendLog(
            setupResult.AdapterInterfaceIndex is { } ifIndex
                ? $"[tun] Using adapter '{_activeTunAdapterName}' (ifIndex {ifIndex}) for runtime monitoring."
                : $"[tun] Using adapter '{_activeTunAdapterName}' for runtime monitoring.");

        AppendLog("[tun] Verifying internet reachability through the TUN route...");

        if (!await _tunModeService.ProbeInternetAsync(cancellationToken))
        {
            ValidationError = "TUN mode came up, but direct internet reachability through the new routes could not be verified.";
            AppendLog("[tun] ERROR: Direct internet probe through the TUN route failed.");
            return false;
        }

        AppendLog("[tun] Direct internet reachability through the TUN route is working.");
        return true;
    }

    private static VpnConnectionMode ParseConnectionMode(string? persistedMode)
    {
        return Enum.TryParse<VpnConnectionMode>(persistedMode, ignoreCase: true, out var parsed)
            ? parsed
            : VpnConnectionMode.Proxy;
    }

    [RelayCommand]
    private async Task RestartAsAdministratorAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            ValidationError = "Could not determine the current executable path for elevation.";
            AppendLog("[tun] ERROR: Could not determine the current executable path for elevation.");
            return;
        }

        try
        {
            const string arguments = "--wait-for-primary-exit";

            AppendLog("[tun] Requesting elevated restart...");

            var elevatedProcess = Process.Start(new ProcessStartInfo
            {
                FileName = processPath,
                Arguments = arguments,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (elevatedProcess is null)
            {
                ValidationError = "Windows did not start the elevated Mishon VPN process.";
                AppendLog("[tun] ERROR: Windows did not start the elevated Mishon VPN process.");
                return;
            }

            ValidationError = string.Empty;
            if (!HasActiveManagedSession)
            {
                AppendLog("[tun] Elevation accepted. No active session needs cleanup. Handing off immediately to the elevated instance...");
            }
            else
            {
                AppendLog("[tun] Elevation accepted. Performing cleanup and handing off to the elevated instance...");
                await PerformExitCleanupAsync();
            }

            if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            ValidationError = "Administrator elevation was canceled. Mishon VPN is still running in the current window.";
            AppendLog("[tun] Elevation was canceled by the user. The current instance will stay open.");
        }
        catch (Exception exception)
        {
            ValidationError = $"Failed to restart as Administrator: {exception.Message}";
            AppendLog($"[tun] ERROR: Failed to restart as Administrator: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task ConfirmTunEnableAsync()
    {
        IsTunEnablePromptVisible = false;
        await RestartAsAdministratorAsync();
    }

    [RelayCommand]
    private void CancelTunEnable()
    {
        IsTunEnablePromptVisible = false;
        SelectedConnectionMode = VpnConnectionMode.Proxy;
        OnPropertyChanged(nameof(IsTunModeSelected));
        OnPropertyChanged(nameof(IsProxyModeSelected));
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        OnPropertyChanged(nameof(LifecycleSummaryText));
        _ = SaveCurrentSettingsAsync();
    }

    partial void OnIsRunningInTrayChanged(bool value)
    {
        OnPropertyChanged(nameof(LifecycleSummaryText));
    }

    partial void OnSelectedConnectionModeChanged(VpnConnectionMode value)
    {
        OnPropertyChanged(nameof(SelectedConnectionModeText));
        OnPropertyChanged(nameof(IsProxyModeSelected));
        OnPropertyChanged(nameof(IsTunModeSelected));
        OnPropertyChanged(nameof(CanEditSystemProxySetting));
        OnPropertyChanged(nameof(TunModeStatusText));
        OnPropertyChanged(nameof(IsTunElevationRequired));
        OnPropertyChanged(nameof(CanRestartAsAdministrator));
        InvalidateGeneratedConfigAfterModeEdit();
        _ = SaveCurrentSettingsAsync();
    }

    partial void OnStartupRecoveryWarningTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasStartupRecoveryWarning));
        OnPropertyChanged(nameof(CanRestartToFinishStartupRecovery));
    }

    partial void OnStartupRecoveryWarningRequiresAdministratorChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRestartToFinishStartupRecovery));
    }

    partial void OnConnectionStateChanged(VpnConnectionState value)
    {
        OnPropertyChanged(nameof(ShouldHideToTrayOnClose));
        OnPropertyChanged(nameof(HasActiveManagedSession));
        OnPropertyChanged(nameof(CanEditParameters));
        OnPropertyChanged(nameof(CanEditSystemProxySetting));
        OnPropertyChanged(nameof(CanUseGeneratedConfigTools));
        OnPropertyChanged(nameof(IsProxyModeSelected));
        OnPropertyChanged(nameof(IsTunModeSelected));
    }

    partial void OnIsSystemProxySupportedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditSystemProxySetting));
    }

    private void InvalidateGeneratedConfigAfterModeEdit()
    {
        if (_generatedConfig is null)
        {
            return;
        }

        ClearGeneratedConfig("Connection mode changed. Generate the config again to refresh the preview.");
        GeneratedConfigPath = string.Empty;
    }

    private bool ShouldPromptForTunEnable()
    {
        if (!OperatingSystem.IsWindows() || _tunModeService is null)
        {
            return false;
        }

        var status = _tunModeService.GetSupportStatus(ResolveRuntimeToolsDirectory());
        return !status.IsElevated;
    }
}

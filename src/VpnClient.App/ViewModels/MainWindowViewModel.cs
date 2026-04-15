using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VpnClient.App.Services;
using VpnClient.Core.Configuration;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private const char ZeroWidthWrapHint = '\u200B';
    private const string DiagnosticsFolderName = "diagnostics";
    private const int MaxVisibleLogEntries = 400;
    private const int MaxDiagnosticsLogEntries = 5000;

    private readonly IClipboardService? _clipboardService;
    private readonly IVpnProfileParser? _profileParser;
    private readonly ISettingsService? _settingsService;
    private readonly ISystemProxyService? _systemProxyService;
    private readonly IVpnSessionService? _vpnSessionService;
    private readonly IXrayConfigBuilder? _xrayConfigBuilder;
    private readonly IXrayProcessService? _xrayProcessService;
    private readonly IConnectionProbeService? _connectionProbeService;
    private readonly IXrayTrafficStatsService? _trafficStatsService;
    private readonly IVpnExitInfoService? _vpnExitInfoService;
    private readonly ITunModeService? _tunModeService;
    private readonly IRuntimeFlowMonitorService? _runtimeFlowMonitorService;
    private XrayConfigBuildResult? _generatedConfig;
    private CancellationTokenSource? _connectCts;
    private readonly object _diagnosticsSync = new();
    private readonly List<string> _sessionLogLines = [];
    private readonly List<string> _xrayStdOutLogLines = [];
    private readonly List<string> _xrayStdErrLogLines = [];
    private ConnectionProbeResult? _lastProbeResult;
    private LocalProxyOptions? _lastProxyOptions;
    private DateTimeOffset? _lastConnectTimestamp;
    private string _lastXrayVersion = string.Empty;
    private bool _lastSystemProxyRequested;
    private bool _lastSystemProxyApplied;
    private bool _disposed;
    private bool _isLoadedFromSettings;
    private bool _handlingUnexpectedXrayFailure;
    private bool _xrayRetainedForDiagnostics;
    private VpnProfile? _pendingParsedProfile;
    private string? _activeTunAdapterName;
    private int? _activeTunAdapterInterfaceIndex;
    private bool _synchronizingUriEditorText;

    // Tracks whether *this* session enabled the system proxy, so we only
    // disable it on disconnect/exit if we were the ones who set it.
    private bool _didAppEnableSystemProxy;

    public MainWindowViewModel()
    {
        ApplyConnectionState(VpnConnectionState.Disconnected);
        DiagnosticsFolderPath = GetDiagnosticsRootPath();

        LogEntries.Add("[app] Application shell initialized.");
    }

    public MainWindowViewModel(
        IVpnSessionService vpnSessionService,
        ISystemProxyService systemProxyService,
        ISettingsService settingsService,
        IVpnProfileParser profileParser,
        IXrayConfigBuilder xrayConfigBuilder,
        IClipboardService clipboardService,
        IXrayProcessService xrayProcessService,
        IConnectionProbeService connectionProbeService,
        IXrayTrafficStatsService trafficStatsService,
        IVpnExitInfoService vpnExitInfoService,
        ITunModeService tunModeService,
        IRuntimeFlowMonitorService runtimeFlowMonitorService)
        : this()
    {
        _clipboardService = clipboardService;
        _profileParser = profileParser;
        _settingsService = settingsService;
        _systemProxyService = systemProxyService;
        _vpnSessionService = vpnSessionService;
        _xrayConfigBuilder = xrayConfigBuilder;
        _xrayProcessService = xrayProcessService;
        _connectionProbeService = connectionProbeService;
        _trafficStatsService = trafficStatsService;
        _vpnExitInfoService = vpnExitInfoService;
        _tunModeService = tunModeService;
        _runtimeFlowMonitorService = runtimeFlowMonitorService;

        IsSystemProxySupported = systemProxyService.IsSupported;

        _xrayProcessService.LogLineReceived += OnXrayLogLineReceived;
        _xrayProcessService.StateChanged += OnXrayStateChanged;
        _trafficStatsService.StatsUpdated += OnTrafficStatsUpdated;
        _trafficStatsService.DiagnosticLogReceived += OnTrafficStatsDiagnosticLogReceived;
        _runtimeFlowMonitorService.SnapshotUpdated += OnRuntimeFlowMonitorSnapshotUpdated;
        _runtimeFlowMonitorService.DiagnosticLogReceived += OnRuntimeFlowMonitorDiagnosticLogReceived;
    }

    private void OnTrafficStatsUpdated()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(ApplyTrafficStatsSnapshot);
    }

    private void OnTrafficStatsDiagnosticLogReceived(string message)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppendLog(message));
    }

    private void OnRuntimeFlowMonitorSnapshotUpdated()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRuntimeConnectionsFromMonitor);
    }

    private void OnRuntimeFlowMonitorDiagnosticLogReceived(string message)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppendLog(message));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    public ObservableCollection<string> LogEntries { get; } = new();

    [ObservableProperty]
    private string vlessUriInput = string.Empty;

    [ObservableProperty]
    private string vlessUriEditorText = string.Empty;

    [ObservableProperty]
    private VpnProfile currentProfile = VpnProfile.Placeholder;

    [ObservableProperty]
    private string validationError = string.Empty;

    [ObservableProperty]
    private string profileSummaryNote = "Parse a VLESS URI or load the last profile from settings.";

    [ObservableProperty]
    private VpnConnectionState connectionState = VpnConnectionState.Disconnected;

    [ObservableProperty]
    private string socksProxyPortText = LocalProxyOptions.Default.SocksPort.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string httpProxyPortText = LocalProxyOptions.Default.HttpPort.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string generatedConfigPreview = string.Empty;

    [ObservableProperty]
    private string generatedConfigSummary = "Parse a VLESS profile to generate an Xray config preview.";

    [ObservableProperty]
    private string generatedConfigPath = string.Empty;

    [ObservableProperty]
    private string statusText = "Disconnected";

    [ObservableProperty]
    private IBrush statusBrush = Brushes.SlateGray;

    [ObservableProperty]
    private bool useSystemProxy;

    [ObservableProperty]
    private bool keepXrayRunningAfterFailedProbe;

    [ObservableProperty]
    private bool isSystemProxySupported = true;

    [ObservableProperty]
    private bool isConnectButtonEnabled = true;

    [ObservableProperty]
    private bool isDisconnectButtonEnabled = false;

    [ObservableProperty]
    private string uploadText = "0 B";

    [ObservableProperty]
    private string downloadText = "0 B";

    [ObservableProperty]
    private bool hasSavedProfile;

    [ObservableProperty]
    private string savedProfileDisplayName = "No profile saved";

    [ObservableProperty]
    private string savedProfileServer = "";

    [ObservableProperty]
    private string savedProfilePort = "";

    [ObservableProperty]
    private string savedProfileSecurity = "";

    [ObservableProperty]
    private string savedProfileMaskedUuid = "";

    [ObservableProperty]
    private string savedProfileNameInput = "";

    [ObservableProperty]
    private string profileNameEditError = "";

    [ObservableProperty]
    private string diagnosticsFolderPath = string.Empty;

    public bool HasProfileNameEditError => !string.IsNullOrWhiteSpace(ProfileNameEditError);

    public bool HasGeneratedConfig => !string.IsNullOrWhiteSpace(GeneratedConfigPreview);

    public bool CanUseGeneratedConfigTools => CanEditParameters && HasGeneratedConfig;

    public bool HasGeneratedConfigPath => !string.IsNullOrWhiteSpace(GeneratedConfigPath);

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public bool HasDiagnosticsFolderPath => !string.IsNullOrWhiteSpace(DiagnosticsFolderPath);

    public string LocalHttpProxyStatusText => $"HTTP 127.0.0.1:{HttpProxyPortText}";

    public string SelectedEndpointStatusText =>
        string.IsNullOrWhiteSpace(CurrentProfile.SourceUri)
            ? "No endpoint selected"
            : CurrentProfile.Endpoint.HostPort;

    /// <summary>
    /// Call once at startup to restore the last session's settings.
    /// On first launch, loads the sample profile.
    /// </summary>
    public async Task InitializeFromSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (_isLoadedFromSettings || _settingsService is null)
        {
            return;
        }

        try
        {
            var settings = await _settingsService.LoadAsync(cancellationToken);

            // Restore proxy toggle and ports.
            UseSystemProxy = settings.UseSystemProxy;
            SocksProxyPortText = settings.SocksProxyPort.ToString(CultureInfo.InvariantCulture);
            HttpProxyPortText = settings.HttpProxyPort.ToString(CultureInfo.InvariantCulture);
            CloseToTray = settings.CloseToTray;
            SelectedConnectionMode = ParseConnectionMode(settings.ConnectionMode);

            AppendLog("[settings] Loaded settings from disk.");

            bool isFirstRun = !settings.FirstRunComplete && string.IsNullOrWhiteSpace(settings.ProfileVlessUri);

            // Restore saved profile if present.
            if (!string.IsNullOrWhiteSpace(settings.ProfileVlessUri))
            {
                VlessUriInput = settings.ProfileVlessUri;
                SavedProfileNameInput = settings.ProfileName ?? string.Empty;

                // Parse the restored URI to populate the profile.
                var result = _profileParser?.TryParse(settings.ProfileVlessUri);

                if (result?.IsSuccess == true && result.Profile is not null)
                {
                    CurrentProfile = result.Profile;
                    HasSavedProfile = true;
                    SavedProfileDisplayName = CurrentProfile.DisplayName;
                    SavedProfileServer = CurrentProfile.Endpoint.Host;
                    SavedProfilePort = CurrentProfile.Endpoint.PortDisplay;
                    SavedProfileSecurity = CurrentProfile.Endpoint.SecurityDisplay;
                    SavedProfileMaskedUuid = CurrentProfile.Endpoint.MaskedUserIdDisplay;

                    ProfileSummaryNote = $"Restored profile '{CurrentProfile.DisplayName}' from the previous session.";
                    ApplyConnectionState(VpnConnectionState.Disconnected);
                    AppendLog($"[profile] Restored '{CurrentProfile.DisplayName}' from settings.");

                    // Auto-generate config for the restored profile.
                    GenerateXrayConfig();
                }
                else
                {
                    ProfileSummaryNote = "A saved profile was found but could not be parsed. It may have been modified or corrupted.";
                    AppendLog("[profile] Saved profile from settings could not be parsed.");
                }
            }
            else if (isFirstRun)
            {
                // First launch: load the sample profile.
                AppendLog("[profile] First launch detected. Loading sample profile.");
                LoadSampleProfile();
            }

            // Mark first run complete after everything is initialized.
            // This is the single save point for first-run — it includes
            // the sample profile data if one was loaded above.
            if (isFirstRun)
            {
                int.TryParse(SocksProxyPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var socksPort);
                int.TryParse(HttpProxyPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var httpPort);

                settings = settings with
                {
                    FirstRunComplete = true,
                    UseSystemProxy = UseSystemProxy,
                    SocksProxyPort = socksPort > 0 ? socksPort : LocalProxyOptions.Default.SocksPort,
                    HttpProxyPort = httpPort > 0 ? httpPort : LocalProxyOptions.Default.HttpPort,
                    ProfileName = HasSavedProfile ? SavedProfileNameInput : null,
                    ProfileVlessUri = HasSavedProfile ? CurrentProfile.SourceUri : null,
                    CloseToTray = CloseToTray,
                    ConnectionMode = SelectedConnectionMode.ToString()
                };
                await _settingsService.SaveAsync(settings, cancellationToken);
            }

            _isLoadedFromSettings = true;
        }
        catch (Exception ex)
        {
            AppendLog($"[settings] Failed to load settings: {ex.Message}");
            _isLoadedFromSettings = true;
        }
    }

    private void LoadSampleProfile()
    {
        if (_profileParser is null)
        {
            AppendLog("[profile] Parser unavailable — skipping sample profile.");
            return;
        }

        VlessUriInput = VpnProfile.SampleVlessUri;
        var result = _profileParser.TryParse(VpnProfile.SampleVlessUri);

        if (result.IsSuccess && result.Profile is not null)
        {
            CurrentProfile = result.Profile;
            HasSavedProfile = true;
            SavedProfileDisplayName = CurrentProfile.DisplayName;
            SavedProfileServer = CurrentProfile.Endpoint.Host;
            SavedProfilePort = CurrentProfile.Endpoint.PortDisplay;
            SavedProfileSecurity = CurrentProfile.Endpoint.SecurityDisplay;
            SavedProfileMaskedUuid = CurrentProfile.Endpoint.MaskedUserIdDisplay;
            SavedProfileNameInput = CurrentProfile.Name ?? CurrentProfile.DisplayName;
            ProfileNameEditError = string.Empty;

            ProfileSummaryNote = $"Sample profile loaded: {CurrentProfile.DisplayName}";
            ApplyConnectionState(VpnConnectionState.Disconnected);
            AppendLog($"[profile] Sample profile ready — {CurrentProfile.Endpoint.HostPort}, REALITY, TCP, vision flow.");

            // Auto-generate config for the sample profile.
            GenerateXrayConfig();
        }
        else
        {
            ProfileSummaryNote = "Sample profile could not be parsed. Check the URI format.";
            AppendLog("[profile] Sample profile parse failed.");
        }
    }

    /// <summary>
    /// Persists current window size, proxy settings, and ports to disk.
    /// </summary>
    public async Task SaveCurrentSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (_settingsService is null)
        {
            return;
        }

        try
        {
            var snapshot = await _settingsService.LoadAsync(cancellationToken);

            int.TryParse(SocksProxyPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var socksPort);
            int.TryParse(HttpProxyPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var httpPort);

            snapshot = snapshot with
            {
                UseSystemProxy = UseSystemProxy,
                SocksProxyPort = socksPort > 0 ? socksPort : LocalProxyOptions.Default.SocksPort,
                HttpProxyPort = httpPort > 0 ? httpPort : LocalProxyOptions.Default.HttpPort,
                ProfileName = HasSavedProfile ? SavedProfileNameInput : null,
                ProfileVlessUri = HasSavedProfile ? CurrentProfile.SourceUri : null,
                CloseToTray = CloseToTray,
                ConnectionMode = SelectedConnectionMode.ToString(),
                FirstRunComplete = true
            };

            await _settingsService.SaveAsync(snapshot, cancellationToken);
        }
        catch (Exception ex)
        {
            AppendLog($"[settings] Failed to save settings: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ParseVlessUri()
    {
        if (HasActiveManagedSession)
        {
            ValidationError = "Disconnect the current session before changing the profile or connection parameters.";
            AppendLog("[profile] Parse requested while a session is active. Disconnect first to edit the profile.");
            return;
        }

        if (_profileParser is null)
        {
            ValidationError = "The VLESS parser service is not available.";
            if (!HasActiveManagedSession)
            {
                CurrentProfile = VpnProfile.Placeholder;
                ProfileSummaryNote = "Dependency injection must provide the parser at runtime.";
                ClearGeneratedConfig("Config preview is unavailable because the parser service is missing.");
                ApplyConnectionState(VpnConnectionState.Disconnected);
            }
            AppendLog("[validation] Parser service is unavailable.");
            return;
        }

        var trimmedInput = NormalizeUriInput(VlessUriInput);

        if (string.IsNullOrWhiteSpace(trimmedInput))
        {
            ValidationError = "Paste a VLESS URI before parsing.";
            if (!HasActiveManagedSession)
            {
                CurrentProfile = VpnProfile.Placeholder;
                ProfileSummaryNote = "The input field is empty.";
                ClearGeneratedConfig("Generate the Xray preview after a valid VLESS profile has been parsed.");
                ApplyConnectionState(VpnConnectionState.Disconnected);
                HasSavedProfile = false;
            }
            AppendLog("[validation] Input is empty.");
            return;
        }

        var result = _profileParser.TryParse(trimmedInput);

        if (!result.IsSuccess || result.Profile is null)
        {
            ValidationError = result.ErrorMessage ?? "The VLESS URI could not be parsed.";
            if (!HasActiveManagedSession)
            {
                CurrentProfile = VpnProfile.Placeholder;
                ProfileSummaryNote = "Correct the URI and parse again to populate the profile summary.";
                ClearGeneratedConfig("Generate the Xray preview after a valid VLESS profile has been parsed.");
                ApplyConnectionState(VpnConnectionState.Error, "Invalid URI");
                HasSavedProfile = false;
            }
            AppendLog($"[validation] {ValidationError}");
            return;
        }

        ValidationError = string.Empty;

        ApplyParsedProfile(result.Profile, "Profile parsed successfully. Edit the name below if needed.", persistSettings: true);
        ApplyConnectionState(VpnConnectionState.Disconnected);
        AppendLog($"[profile] Parsed '{CurrentProfile.DisplayName}' for {CurrentProfile.Endpoint.HostPort}.");
    }

    [RelayCommand]
    private async Task RenameProfileAsync()
    {
        if (HasActiveManagedSession)
        {
            ProfileNameEditError = "Disconnect the current session before renaming the profile.";
            AppendLog("[profile] Rename requested while a session is active. Disconnect first to change the profile name.");
            return;
        }

        var trimmed = SavedProfileNameInput.Trim();

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            ProfileNameEditError = "Profile name cannot be empty.";
            return;
        }

        if (trimmed.Length > 120)
        {
            ProfileNameEditError = "Profile name must be 120 characters or less.";
            return;
        }

        try
        {
            if (_settingsService is not null)
            {
                await _settingsService.UpdateProfileNameAsync(trimmed);
            }

            ProfileNameEditError = string.Empty;
            AppendLog($"[profile] Renamed profile to '{trimmed}'.");
        }
        catch (Exception ex)
        {
            ProfileNameEditError = ex.Message;
            AppendLog($"[profile] Rename failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ClearSavedProfileAsync()
    {
        if (HasActiveManagedSession)
        {
            ValidationError = "Disconnect the current session before clearing the saved profile.";
            AppendLog("[profile] Clear requested while a session is active. Disconnect first to avoid interrupting the running session.");
            return;
        }

        if (_settingsService is not null)
        {
            await _settingsService.ClearProfileAsync();
        }

        HasSavedProfile = false;
        SavedProfileDisplayName = "No profile saved";
        SavedProfileServer = "";
        SavedProfilePort = "";
        SavedProfileSecurity = "";
        SavedProfileMaskedUuid = "";
        SavedProfileNameInput = "";
        VlessUriInput = "";
        CurrentProfile = VpnProfile.Placeholder;
        ProfileSummaryNote = "Saved profile cleared. Paste a new VLESS URI to import.";
        ClearGeneratedConfig("Profile was cleared.");
        ApplyConnectionState(VpnConnectionState.Disconnected);
        AppendLog("[profile] Saved profile cleared.");
    }

    [RelayCommand]
    private void GenerateXrayConfig()
    {
        if (HasActiveManagedSession)
        {
            ValidationError = "Disconnect the current session before changing the generated config or connection parameters.";
            AppendLog("[config] Generate requested while a session is active. Disconnect first to change the config.");
            return;
        }

        GeneratedConfigPath = string.Empty;

        if (_xrayConfigBuilder is null)
        {
            ValidationError = "The Xray config builder service is not available.";
            ClearGeneratedConfig("Dependency injection must provide the Xray config builder at runtime.");
            if (!HasActiveManagedSession)
            {
                ApplyConnectionState(VpnConnectionState.Disconnected);
            }
            AppendLog("[config] Xray config builder is unavailable.");
            return;
        }

        if (string.IsNullOrWhiteSpace(CurrentProfile.SourceUri))
        {
            ValidationError = "Parse a VLESS URI before generating an Xray config.";
            ClearGeneratedConfig("Generate the config after a valid VLESS profile has been parsed.");
            if (!HasActiveManagedSession)
            {
                ApplyConnectionState(VpnConnectionState.Error, "No profile");
            }
            AppendLog("[config] Config generation requested without a parsed profile.");
            return;
        }

        if (!TryCreateLocalProxyOptions(out var proxyOptions, out var validationMessage))
        {
            ValidationError = validationMessage;
            ClearGeneratedConfig("Fix the local proxy port values and generate the config again.");
            if (!HasActiveManagedSession)
            {
                ApplyConnectionState(VpnConnectionState.Error, "Invalid ports");
            }
            AppendLog($"[config] {validationMessage}");
            return;
        }

        try
        {
            _generatedConfig = _xrayConfigBuilder.Build(CurrentProfile, proxyOptions, SelectedConnectionMode);
            GeneratedConfigPreview = _generatedConfig.PreviewJson;
            GeneratedConfigSummary = _generatedConfig.Summary;
        ValidationError = string.Empty;
        if (!HasActiveManagedSession)
        {
            ApplyConnectionState(VpnConnectionState.Disconnected);
        }
        AppendLog($"[config] Prepared {SelectedConnectionModeText} Xray config preview for SOCKS5 {proxyOptions.SocksPort} and HTTP {proxyOptions.HttpPort}.");
        }
        catch (XrayConfigBuildException exception)
        {
            ValidationError = exception.Message;
            ClearGeneratedConfig("The parsed profile could not be converted into an Xray config for this step.");
            if (!HasActiveManagedSession)
            {
                ApplyConnectionState(VpnConnectionState.Error, "Config build failed");
            }
            AppendLog($"[config] {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task CopyGeneratedConfigAsync()
    {
        if (_generatedConfig is null)
        {
            ValidationError = "Generate an Xray config before copying it.";
            AppendLog("[config] Copy requested before a config was generated.");
            return;
        }

        if (_clipboardService is null)
        {
            ValidationError = "Clipboard access is not available.";
            AppendLog("[config] Clipboard service is unavailable.");
            return;
        }

        try
        {
            await _clipboardService.SetTextAsync(_generatedConfig.Json);
            ValidationError = string.Empty;
            AppendLog("[config] Generated Xray config copied to the clipboard.");
        }
        catch (Exception exception)
        {
            ValidationError = exception.Message;
            AppendLog($"[config] Clipboard copy failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task WriteGeneratedConfigToAppDataAsync()
    {
        if (_generatedConfig is null)
        {
            ValidationError = "Generate an Xray config before writing it to AppData.";
            AppendLog("[config] Write requested before a config was generated.");
            return;
        }

        if (_xrayConfigBuilder is null)
        {
            ValidationError = "The Xray config builder service is not available.";
            AppendLog("[config] Config file write failed because the builder service is unavailable.");
            return;
        }

        try
        {
            GeneratedConfigPath = await EnsureGeneratedConfigPathAsync();
            ValidationError = string.Empty;
            AppendLog("[config] Generated Xray config written to AppData.");
        }
        catch (Exception exception)
        {
            ValidationError = exception.Message;
            AppendLog($"[config] Config file write failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task CopyGeneratedConfigPathAsync()
    {
        if (_clipboardService is null)
        {
            ValidationError = "Clipboard access is not available.";
            AppendLog("[config] Clipboard service is unavailable.");
            return;
        }

        try
        {
            var configPath = await EnsureGeneratedConfigPathAsync();

            if (string.IsNullOrWhiteSpace(configPath))
            {
                ValidationError = "Generate an Xray config before copying its path.";
                AppendLog("[config] Config path copy requested before a config file existed on disk.");
                return;
            }

            await _clipboardService.SetTextAsync(configPath);
            ValidationError = string.Empty;
            AppendLog("[config] Generated config path copied to the clipboard.");
        }
        catch (Exception exception)
        {
            ValidationError = exception.Message;
            AppendLog($"[config] Config path copy failed: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task SaveFullRuntimeDiagnosticsAsync()
    {
        try
        {
            var diagnosticsRoot = GetDiagnosticsRootPath();
            Directory.CreateDirectory(diagnosticsRoot);

            var connectTimestamp = _lastConnectTimestamp ?? DateTimeOffset.Now;
            var bundlePath = Path.Combine(
                diagnosticsRoot,
                $"session-{connectTimestamp:yyyyMMdd-HHmmssfff}");

            Directory.CreateDirectory(bundlePath);

            var configPath = await EnsureGeneratedConfigPathAsync();
            var snapshot = CaptureDiagnosticsSnapshot();
            var summaryPath = Path.Combine(bundlePath, "summary.txt");
            var probePath = Path.Combine(bundlePath, "probe-results.txt");
            var stdoutPath = Path.Combine(bundlePath, "xray-stdout.log");
            var stderrPath = Path.Combine(bundlePath, "xray-stderr.log");
            var sessionLogPath = Path.Combine(bundlePath, "session.log");
            var activityLogPath = Path.Combine(bundlePath, "activity.log");
            var generatedConfigOutputPath = Path.Combine(bundlePath, "generated-config.json");

            await File.WriteAllTextAsync(summaryPath, BuildDiagnosticsSummary(configPath, snapshot));
            await File.WriteAllTextAsync(probePath, BuildProbeSummary(snapshot.ProbeResult));
            await File.WriteAllTextAsync(stdoutPath, string.Join(Environment.NewLine, snapshot.StdOutLines));
            await File.WriteAllTextAsync(stderrPath, string.Join(Environment.NewLine, snapshot.StdErrLines));
            await File.WriteAllTextAsync(sessionLogPath, string.Join(Environment.NewLine, snapshot.SessionLogLines));
            await File.WriteAllTextAsync(activityLogPath, string.Join(Environment.NewLine, LogEntries));

            if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
            {
                File.Copy(configPath, generatedConfigOutputPath, overwrite: true);
            }
            else if (_generatedConfig is not null)
            {
                await File.WriteAllTextAsync(generatedConfigOutputPath, _generatedConfig.Json);
            }

            DiagnosticsFolderPath = bundlePath;
            ValidationError = string.Empty;
            AppendLog($"[diagnostics] Saved full runtime diagnostics to {bundlePath}.");
        }
        catch (Exception exception)
        {
            ValidationError = exception.Message;
            AppendLog($"[diagnostics] Failed to save diagnostics: {exception.Message}");
        }
    }

    [RelayCommand]
    private void OpenDiagnosticsFolder()
    {
        var folderPath = string.IsNullOrWhiteSpace(DiagnosticsFolderPath)
            ? GetDiagnosticsRootPath()
            : DiagnosticsFolderPath;

        try
        {
            Directory.CreateDirectory(folderPath);

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folderPath}\"",
                UseShellExecute = true
            });

            ValidationError = string.Empty;
            AppendLog($"[diagnostics] Opened diagnostics folder: {folderPath}");
        }
        catch (Exception exception)
        {
            ValidationError = exception.Message;
            AppendLog($"[diagnostics] Failed to open diagnostics folder: {exception.Message}");
        }
    }

    [RelayCommand]
    private async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        ApplyPendingParsedProfileIfAny();

        if (string.IsNullOrWhiteSpace(CurrentProfile.SourceUri))
        {
            ValidationError = "Parse a VLESS URI before using the connection controls.";
            ApplyConnectionState(VpnConnectionState.Error, "No profile");
            AppendLog("[validation] Connect requested without a parsed profile.");
            return;
        }

        if (_generatedConfig is null)
        {
            AppendLog("[connect] No generated config is cached. Building it automatically before connect...");
            GenerateXrayConfig();

            if (_generatedConfig is null)
            {
                ValidationError = "The Xray config could not be generated automatically. Check the profile and local proxy settings.";
                ApplyConnectionState(VpnConnectionState.Error, "No config");
                AppendLog("[connect] Automatic config generation failed. Connection aborted.");
                return;
            }
        }

        string configPath;
        try
        {
            configPath = await _xrayConfigBuilder!.WriteToAppDataAsync(_generatedConfig, cancellationToken);
            GeneratedConfigPath = configPath;
        }
        catch (Exception ex)
        {
            ValidationError = $"Failed to write config: {ex.Message}";
            ApplyConnectionState(VpnConnectionState.Error, "Config write failed");
            AppendLog($"[connect] Config write failed: {ex.Message}");
            return;
        }

        ValidationError = string.Empty;
        ApplyConnectionState(VpnConnectionState.Connecting);
        IsConnectButtonEnabled = false;
        IsDisconnectButtonEnabled = false;
        ResetConnectionTelemetryDisplay();
        SetRunningInTray(false);

        var selectedMode = _generatedConfig.ConnectionMode;
        _lastStartedConnectionMode = selectedMode;

        if (selectedMode == VpnConnectionMode.Tun && _tunModeService is not null)
        {
            var supportStatus = _tunModeService.GetSupportStatus(ResolveRuntimeToolsDirectory());
            if (!supportStatus.IsReady)
            {
                ValidationError = supportStatus.FailureReason ?? "TUN mode is not ready on this system.";
                ApplyConnectionState(VpnConnectionState.Error, "TUN unavailable");
                AppendLog($"[tun] ERROR: {ValidationError}");
                UpdateButtonStates();
                return;
            }
        }

        AppendLog($"[connect] Starting xray process in {selectedMode switch { VpnConnectionMode.Tun => "TUN mode", _ => "Proxy mode" }}...");

        try
        {
            _connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            BeginDiagnosticsSession(configPath, _generatedConfig.LocalProxyOptions);

            if (_xrayProcessService is null)
            {
                throw new InvalidOperationException("XrayProcessService is not available.");
            }

            var ports = _generatedConfig.LocalProxyOptions;
            await _xrayProcessService.StartAsync(
                configPath,
                portsToFreeze: [ports.SocksPort, ports.HttpPort, XrayRuntimeDefaults.MetricsPort],
                cancellationToken: _connectCts.Token);

            AppendLog("[connect] Xray process started. Verifying proxy readiness and internet reachability...");

            var probeResult = await VerifyConnectivityAsync(
                CurrentProfile,
                ports,
                _connectCts.Token,
                includeOutboundHttpProbes: selectedMode != VpnConnectionMode.Tun);

            if (!probeResult.IsSuccess)
            {
                ValidationError = probeResult.FailureReason ?? "Connectivity verification failed.";
                if (KeepXrayRunningAfterFailedProbe)
                {
                    _xrayRetainedForDiagnostics = true;
                    AppendLog("[connect] Connectivity verification failed. Leaving xray running for diagnostics because debug mode is ON.");
                }
                else
                {
                    AppendLog("[connect] Connectivity verification failed. Stopping xray...");
                    await _xrayProcessService.StopAsync(_connectCts.Token);
                }

                ApplyConnectionState(VpnConnectionState.Error, "Connectivity test failed");
                return;
            }

            if (selectedMode == VpnConnectionMode.Tun)
            {
                _lastSystemProxyApplied = false;
                _xrayRetainedForDiagnostics = false;

                if (!await PrepareTunModeAsync(_connectCts.Token))
                {
                    AppendLog("[connect] TUN mode setup failed. Releasing runtime state...");
                    await DisconnectCoreAsync(
                        fullCleanup: true,
                        originTag: "connect",
                        CancellationToken.None);
                    return;
                }

                AppendLog("[tun] System traffic is now routed through the Wintun adapter.");

                if (probeResult.SkippedOutboundHttpProbes)
                {
                    AppendLog("[tun] Fast warm-up completed. Direct TUN route verification succeeded without waiting for the slower proxy-based HTTP probe.");
                }
            }
            else
            {
                var systemProxyApplied = await TryEnableSystemProxyIfNeededAsync(_connectCts.Token);
                _lastSystemProxyApplied = UseSystemProxy && systemProxyApplied;
                _xrayRetainedForDiagnostics = false;

                if (UseSystemProxy)
                {
                    if (systemProxyApplied)
                    {
                        AppendLog("[proxy] Windows system proxy now points to the local HTTP inbound.");
                    }
                    else
                    {
                        ValidationError = "The tunnel is ready, but the Windows system proxy could not be enabled. Browsers will not switch automatically.";
                        AppendLog("[proxy] WARNING: Automatic browser routing is unavailable until the system proxy can be enabled.");
                    }
                }
                else
                {
                    AppendLog(
                        $"[proxy] System proxy is OFF. Configure apps manually if needed: " +
                        $"HTTP {ports.HttpProxyEndpoint}, SOCKS5 {ports.SocksProxyEndpoint}.");
                }
            }

            ApplyConnectionState(VpnConnectionState.Connected);
            AppendLog(selectedMode == VpnConnectionMode.Tun
                ? "[connect] Internet reachability confirmed. TUN mode is active."
                : "[connect] Internet reachability confirmed through the local HTTP proxy.");
            StartConnectionMonitoring(ports, _connectCts.Token);
        }
        catch (OperationCanceledException)
        {
            AppendLog("[connect] Connection was cancelled.");
            StopConnectionMonitoring(resetSessionCounters: true);
            ApplyConnectionState(VpnConnectionState.Disconnected);
        }
        catch (FileNotFoundException ex)
        {
            AppendLog($"[connect] ERROR: {ex.Message}");
            StopConnectionMonitoring(resetSessionCounters: true);
            ApplyConnectionState(VpnConnectionState.Error, "xray.exe not found");
            ValidationError = $"xray.exe not found: {ex.Message}";
        }
        catch (Exception ex)
        {
            AppendLog($"[connect] ERROR: {ex.Message}");
            StopConnectionMonitoring(resetSessionCounters: true);
            ApplyConnectionState(VpnConnectionState.Error, "xray failed to start");
            ValidationError = $"Connection failed: {ex.Message}";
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

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await DisconnectCoreAsync(
            fullCleanup: false,
            originTag: "disconnect",
            CancellationToken.None);
    }

    [RelayCommand]
    private async Task CopyLogsAsync()
    {
        if (_clipboardService is null)
        {
            AppendLog("[logs] Clipboard service is unavailable.");
            return;
        }

        var allLogs = string.Join(Environment.NewLine, LogEntries);
        try
        {
            await _clipboardService.SetTextAsync(allLogs);
            AppendLog("[logs] Logs copied to clipboard.");
        }
        catch (Exception ex)
        {
            AppendLog($"[logs] Failed to copy logs: {ex.Message}");
        }
    }

    partial void OnValidationErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasValidationError));
    }

    partial void OnProfileNameEditErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasProfileNameEditError));
    }

    partial void OnGeneratedConfigPreviewChanged(string value)
    {
        OnPropertyChanged(nameof(HasGeneratedConfig));
        OnPropertyChanged(nameof(CanUseGeneratedConfigTools));
    }

    partial void OnGeneratedConfigPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasGeneratedConfigPath));
    }

    partial void OnVlessUriInputChanged(string value)
    {
        if (_synchronizingUriEditorText)
        {
            return;
        }

        var formatted = FormatUriForEditor(value);
        if (string.Equals(VlessUriEditorText, formatted, StringComparison.Ordinal))
        {
            return;
        }

        _synchronizingUriEditorText = true;
        try
        {
            VlessUriEditorText = formatted;
        }
        finally
        {
            _synchronizingUriEditorText = false;
        }
    }

    partial void OnVlessUriEditorTextChanged(string value)
    {
        if (_synchronizingUriEditorText)
        {
            return;
        }

        var normalized = NormalizeUriInput(value);
        var formatted = FormatUriForEditor(normalized);

        _synchronizingUriEditorText = true;
        try
        {
            if (!string.Equals(VlessUriInput, normalized, StringComparison.Ordinal))
            {
                VlessUriInput = normalized;
            }

            if (!string.Equals(value, formatted, StringComparison.Ordinal))
            {
                VlessUriEditorText = formatted;
            }
        }
        finally
        {
            _synchronizingUriEditorText = false;
        }
    }

    partial void OnCurrentProfileChanged(VpnProfile value)
    {
        OnPropertyChanged(nameof(SelectedEndpointStatusText));
    }

    partial void OnSavedProfileServerChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedEndpointStatusText));
    }

    partial void OnSavedProfilePortChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedEndpointStatusText));
    }

    partial void OnDiagnosticsFolderPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasDiagnosticsFolderPath));
    }

    partial void OnSocksProxyPortTextChanged(string value)
    {
        InvalidateGeneratedConfigAfterPortEdit();
        _ = SaveCurrentSettingsAsync();
    }

    partial void OnHttpProxyPortTextChanged(string value)
    {
        OnPropertyChanged(nameof(LocalHttpProxyStatusText));
        InvalidateGeneratedConfigAfterPortEdit();
        _ = SaveCurrentSettingsAsync();
    }

    partial void OnUseSystemProxyChanged(bool value)
    {
        var state = value ? "enabled" : "disabled";
        AppendLog($"[proxy] Use system proxy toggled {state}. Will apply on next connect.");

        if (SelectedConnectionMode == VpnConnectionMode.Tun && value)
        {
            AppendLog("[proxy] TUN mode ignores the Windows system proxy toggle because routing is done with a Wintun adapter.");
        }

        _ = SaveCurrentSettingsAsync();
    }

    partial void OnKeepXrayRunningAfterFailedProbeChanged(bool value)
    {
        var state = value ? "enabled" : "disabled";
        AppendLog($"[diagnostics] Keep Xray running after failed probe is {state}.");
    }

    private void ApplyConnectionState(VpnConnectionState state, string? errorHint = null)
    {
        ConnectionState = state;

        switch (state)
        {
            case VpnConnectionState.Disconnected:
                StatusText = "Disconnected";
                StatusBrush = Brushes.SlateGray;
                break;

            case VpnConnectionState.Connecting:
                StatusText = "Connecting";
                StatusBrush = Brushes.DarkGoldenrod;
                break;

            case VpnConnectionState.Connected:
                StatusText = "Connected";
                StatusBrush = Brushes.SeaGreen;
                break;

            case VpnConnectionState.Disconnecting:
                StatusText = "Disconnecting";
                StatusBrush = Brushes.DarkGoldenrod;
                break;

            case VpnConnectionState.Error:
                StatusText = errorHint ?? "Error";
                StatusBrush = Brushes.IndianRed;
                break;

            default:
                StatusText = "Unknown";
                StatusBrush = Brushes.SlateGray;
                break;
        }
    }

    private void UpdateButtonStates()
    {
        var canConnect = ConnectionState == VpnConnectionState.Disconnected ||
                         (ConnectionState == VpnConnectionState.Error && !_xrayRetainedForDiagnostics);
        var canDisconnect = ConnectionState == VpnConnectionState.Connected ||
                            ConnectionState == VpnConnectionState.Connecting ||
                            ConnectionState == VpnConnectionState.Disconnecting ||
                            _xrayRetainedForDiagnostics;

        IsConnectButtonEnabled = canConnect;
        IsDisconnectButtonEnabled = canDisconnect;
    }

    private async Task<bool> TryEnableSystemProxyIfNeededAsync(CancellationToken cancellationToken)
    {
        if (_systemProxyService is null || !_systemProxyService.IsSupported || !UseSystemProxy)
        {
            if (UseSystemProxy && _systemProxyService is not null && !_systemProxyService.IsSupported)
            {
                AppendLog("[proxy] System proxy toggle is ON but the current OS does not support it.");
                return false;
            }

            return true;
        }

        if (!TryGetHttpProxyEndpoint(out var endpoint))
        {
            AppendLog("[proxy] Cannot determine HTTP proxy endpoint from config. Skipping system proxy setup.");
            return false;
        }

        try
        {
            var previousProxyState = await _systemProxyService.GetCurrentAsync(cancellationToken);
            await PersistSystemProxyBackupAsync(previousProxyState, endpoint, cancellationToken);

            AppendLog($"[proxy] Enabling system HTTP/HTTPS proxy: {endpoint}");
            await _systemProxyService.SetEnabledAsync(true, endpoint, cancellationToken);
            _didAppEnableSystemProxy = true;
            AppendLog($"[proxy] System proxy enabled for HTTP/HTTPS via {endpoint}.");
            return true;
        }
        catch (Exception ex)
        {
            AppendLog($"[proxy] ERROR enabling system proxy: {ex.Message}");
            _didAppEnableSystemProxy = false;
            return false;
        }
    }

    private async Task TryDisableSystemProxyAsync()
    {
        if (_systemProxyService is null || !_systemProxyService.IsSupported)
        {
            AppendLog("[proxy] System proxy cleanup skipped - service unavailable.");
            _didAppEnableSystemProxy = false;
            return;
        }

        try
        {
            var shouldDisable = _didAppEnableSystemProxy;
            var backupState = await GetPendingSystemProxyRestoreAsync();

            if (!shouldDisable && TryCreateLocalProxyOptions(out var localProxyOptions, out _))
            {
                var currentProxyState = await _systemProxyService.GetCurrentAsync();
                shouldDisable = currentProxyState.MatchesEndpoint(localProxyOptions.HttpProxyEndpoint);

                if (shouldDisable)
                {
                    AppendLog($"[proxy] Detected stale WinINET proxy pointing to {localProxyOptions.HttpProxyEndpoint}. Releasing it...");
                }
            }

            if (!shouldDisable)
            {
                if (backupState is not null)
                {
                    await ClearSystemProxyBackupAsync();
                }

                return;
            }

            if (backupState is not null)
            {
                AppendLog("[proxy] Restoring previous system proxy state...");
                await _systemProxyService.SetStateAsync(backupState);
                await ClearSystemProxyBackupAsync();
                AppendLog("[proxy] Previous system proxy state restored.");
            }
            else
            {
                AppendLog("[proxy] Disabling system proxy...");
                await _systemProxyService.SetEnabledAsync(false);
                AppendLog("[proxy] System proxy disabled.");
            }

            _didAppEnableSystemProxy = false;
        }
        catch (Exception ex)
        {
            AppendLog($"[proxy] ERROR disabling system proxy: {ex.Message}");
            _didAppEnableSystemProxy = false;
        }
    }

    private bool TryGetHttpProxyEndpoint(out string endpoint)
    {
        endpoint = string.Empty;

        if (_generatedConfig is null)
        {
            return false;
        }

        var options = _generatedConfig.LocalProxyOptions;
        endpoint = options.HttpProxyEndpoint;
        return !string.IsNullOrEmpty(endpoint);
    }

    private void OnXrayLogLineReceived(string message)
    {
        CaptureXrayStreamLine(message);
        CaptureSessionLogLine(message);
        CaptureRuntimeConnectionFromXrayLog(message);

        if (!ShouldDisplayLiveXrayLogLine(message))
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            AppendLiveLog(message);
        });
    }

    private void OnXrayStateChanged(XrayProcessState state)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            AppendLog($"[xray] State changed to: {state}");

            if (state == XrayProcessState.Error
                && ConnectionState is VpnConnectionState.Connecting or VpnConnectionState.Connected
                && !_handlingUnexpectedXrayFailure)
            {
                _handlingUnexpectedXrayFailure = true;
                _ = HandleUnexpectedXrayFailureAsync();
            }
        });
    }

    private async Task<ConnectionProbeResult> VerifyConnectivityAsync(
        VpnProfile profile,
        LocalProxyOptions proxyOptions,
        CancellationToken cancellationToken,
        bool includeOutboundHttpProbes = true)
    {
        if (_connectionProbeService is null)
        {
            const string message = "Connectivity probe service is not available.";
            AppendLog($"[probe] ERROR: {message}");

            return new ConnectionProbeResult(
                RemoteEndpointReachable: false,
                SocksInboundReady: false,
                HttpInboundReady: false,
                LocalDnsResolved: false,
                OutboundIpReachable: false,
                InternetReachable: false,
                SkippedOutboundHttpProbes: false,
                FailureReason: message,
                LogLines: [$"[probe] ERROR: {message}"]);
        }

        var result = await _connectionProbeService.ProbeAsync(profile, proxyOptions, includeOutboundHttpProbes, cancellationToken);
        _lastProbeResult = result;

        foreach (var logLine in result.LogLines)
        {
            AppendLog(logLine);
        }

        if (result.ProxyReady)
        {
            AppendLog($"[connect] Local HTTP proxy is ready on {proxyOptions.HttpProxyEndpoint}.");
        }

        if (result.RemoteEndpointReachable)
        {
            AppendLog($"[connect] Remote server {profile.Endpoint.Host}:{profile.Endpoint.Port} is reachable over TCP.");
        }

        if (!result.SocksInboundReady)
        {
            AppendLog($"[connect] WARNING: Local SOCKS5 proxy is not reachable on {proxyOptions.SocksProxyEndpoint}.");
        }

        if (result.OutboundIpReachable)
        {
            AppendLog("[connect] Outbound connectivity is working through the tunnel.");
        }

        if (result.LocalDnsResolved)
        {
            AppendLog("[connect] Local DNS resolution is working.");
        }

        if (result.InternetReachable)
        {
            AppendLog("[connect] Domain-based internet access is working through the proxy.");
        }

        return result;
    }

    private async Task HandleUnexpectedXrayFailureAsync()
    {
        try
        {
            _xrayRetainedForDiagnostics = false;
            ValidationError = "Xray stopped unexpectedly. Check the activity log for the exact failure.";
            StopConnectionMonitoring(resetSessionCounters: false);
            await TryDisableSystemProxyAsync();
            ApplyConnectionState(VpnConnectionState.Error, "xray stopped");
            UpdateButtonStates();
        }
        finally
        {
            _handlingUnexpectedXrayFailure = false;
        }
    }

    private bool TryCreateLocalProxyOptions(
        out LocalProxyOptions localProxyOptions,
        out string validationMessage)
    {
        if (!int.TryParse(
                SocksProxyPortText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var socksPort))
        {
            localProxyOptions = LocalProxyOptions.Default;
            validationMessage = "The SOCKS5 port must be a whole number between 1 and 65535.";
            return false;
        }

        if (!int.TryParse(
                HttpProxyPortText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var httpPort))
        {
            localProxyOptions = LocalProxyOptions.Default;
            validationMessage = "The HTTP port must be a whole number between 1 and 65535.";
            return false;
        }

        localProxyOptions = new LocalProxyOptions(
            ListenAddress: LocalProxyOptions.Default.ListenAddress,
            SocksPort: socksPort,
            HttpPort: httpPort);

        validationMessage = string.Empty;
        return true;
    }

    private void InvalidateGeneratedConfigAfterPortEdit()
    {
        if (_generatedConfig is null)
        {
            return;
        }

        ClearGeneratedConfig("Local proxy ports changed. Generate the config again to refresh the preview.");
        GeneratedConfigPath = string.Empty;
    }

    private void ClearGeneratedConfig(string summary)
    {
        _generatedConfig = null;
        GeneratedConfigPreview = string.Empty;
        GeneratedConfigSummary = summary;
    }

    private void ApplyParsedProfile(
        VpnProfile profile,
        string summaryNote,
        bool persistSettings)
    {
        CurrentProfile = profile;
        HasSavedProfile = true;
        SavedProfileDisplayName = profile.DisplayName;
        SavedProfileServer = profile.Endpoint.Host;
        SavedProfilePort = profile.Endpoint.PortDisplay;
        SavedProfileSecurity = profile.Endpoint.SecurityDisplay;
        SavedProfileMaskedUuid = profile.Endpoint.MaskedUserIdDisplay;
        SavedProfileNameInput = profile.Name ?? profile.DisplayName;
        ProfileNameEditError = string.Empty;
        ProfileSummaryNote = summaryNote;
        _pendingParsedProfile = null;

        if (persistSettings)
        {
            _ = SaveCurrentSettingsAsync();
        }

        GenerateXrayConfig();
    }

    private void ApplyPendingParsedProfileIfAny()
    {
        if (_pendingParsedProfile is null || HasActiveManagedSession)
        {
            return;
        }

        var pendingProfile = _pendingParsedProfile;
        ApplyParsedProfile(
            pendingProfile,
            $"Applied queued profile '{pendingProfile.DisplayName}'. Reconnect to use it.",
            persistSettings: true);
        AppendLog($"[profile] Applied queued profile '{pendingProfile.DisplayName}' after the previous session ended.");
    }

    private void AppendLog(string message)
    {
        CaptureSessionLogLine(message);

        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            AppendLiveLog(message);
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() => AppendLiveLog(message));
    }

    private void BeginDiagnosticsSession(string configPath, LocalProxyOptions proxyOptions)
    {
        lock (_diagnosticsSync)
        {
            _sessionLogLines.Clear();
            _xrayStdOutLogLines.Clear();
            _xrayStdErrLogLines.Clear();
            _lastProbeResult = null;
            _lastProxyOptions = proxyOptions;
            _lastConnectTimestamp = DateTimeOffset.Now;
            _lastXrayVersion = string.Empty;
            _lastSystemProxyRequested = UseSystemProxy;
            _lastSystemProxyApplied = false;
        }

        GeneratedConfigPath = configPath;
        _xrayRetainedForDiagnostics = false;
    }

    private async Task<string> EnsureGeneratedConfigPathAsync()
    {
        if (!string.IsNullOrWhiteSpace(GeneratedConfigPath))
        {
            return GeneratedConfigPath;
        }

        if (_generatedConfig is null || _xrayConfigBuilder is null)
        {
            return string.Empty;
        }

        GeneratedConfigPath = await _xrayConfigBuilder.WriteToAppDataAsync(_generatedConfig);
        return GeneratedConfigPath;
    }

    private static string GetDiagnosticsRootPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VpnClient",
            DiagnosticsFolderName);
    }

    private void CaptureXrayStreamLine(string message)
    {
        lock (_diagnosticsSync)
        {
            if (message.StartsWith("[out] ", StringComparison.Ordinal))
            {
                var line = message["[out] ".Length..];
                AppendBounded(_xrayStdOutLogLines, line, MaxDiagnosticsLogEntries);

                if (string.IsNullOrWhiteSpace(_lastXrayVersion)
                    && line.StartsWith("Xray ", StringComparison.OrdinalIgnoreCase))
                {
                    _lastXrayVersion = line;
                }
            }
            else if (message.StartsWith("[err] ", StringComparison.Ordinal))
            {
                AppendBounded(_xrayStdErrLogLines, message["[err] ".Length..], MaxDiagnosticsLogEntries);
            }
        }
    }

    private void CaptureSessionLogLine(string message)
    {
        lock (_diagnosticsSync)
        {
            if (_lastConnectTimestamp is null)
            {
                return;
            }

            AppendBounded(_sessionLogLines, message, MaxDiagnosticsLogEntries);
        }
    }

    private void AppendLiveLog(string message)
    {
        LogEntries.Add(message);

        while (LogEntries.Count > MaxVisibleLogEntries)
        {
            LogEntries.RemoveAt(0);
        }
    }

    private static void AppendBounded(List<string> target, string line, int maxEntries)
    {
        target.Add(line);

        if (target.Count <= maxEntries)
        {
            return;
        }

        target.RemoveRange(0, target.Count - maxEntries);
    }

    private static bool ShouldDisplayLiveXrayLogLine(string message)
    {
        if (!message.StartsWith("[out] ", StringComparison.Ordinal)
            && !message.StartsWith("[err] ", StringComparison.Ordinal))
        {
            return true;
        }

        if (message.StartsWith("[err] ", StringComparison.Ordinal))
        {
            return true;
        }

        if (message.Contains("proxy/tun:", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Contains(" created", StringComparison.OrdinalIgnoreCase)
                || message.Contains(" up", StringComparison.OrdinalIgnoreCase)
                || message.Contains(" down", StringComparison.OrdinalIgnoreCase)
                || message.Contains(" closed", StringComparison.OrdinalIgnoreCase)
                || message.Contains("[Warning]", StringComparison.Ordinal)
                || message.Contains("error", StringComparison.OrdinalIgnoreCase)
                || message.Contains("failed", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        if (message.Contains("[Warning]", StringComparison.Ordinal)
            || message.Contains(" ERROR", StringComparison.Ordinal)
            || message.Contains("Failed to start", StringComparison.OrdinalIgnoreCase)
            || message.Contains("core: Xray", StringComparison.OrdinalIgnoreCase)
            || message.Contains("app/metrics:", StringComparison.OrdinalIgnoreCase)
            || message.Contains("infra/conf/serial:", StringComparison.OrdinalIgnoreCase)
            || message.Contains("app/dns:", StringComparison.OrdinalIgnoreCase)
            || message.Contains("listening TCP", StringComparison.OrdinalIgnoreCase)
            || message.Contains("listening UDP", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (message.Contains("[Info] [", StringComparison.Ordinal)
            || message.Contains(" accepted //", StringComparison.Ordinal)
            || message.Contains("proxy/http: request to Method [CONNECT]", StringComparison.OrdinalIgnoreCase)
            || message.Contains("app/dispatcher:", StringComparison.OrdinalIgnoreCase)
            || message.Contains("transport/internet/tcp: dialing TCP", StringComparison.OrdinalIgnoreCase)
            || message.Contains("proxy/vless/outbound: tunneling request", StringComparison.OrdinalIgnoreCase)
            || message.Contains("outbound/vless[", StringComparison.OrdinalIgnoreCase)
            || message.Contains("inbound/tun[", StringComparison.OrdinalIgnoreCase)
            || message.Contains("router:", StringComparison.OrdinalIgnoreCase)
            || message.Contains("found process path", StringComparison.OrdinalIgnoreCase)
            || message.Contains("proxy/socks: Connection closed immediately", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed to read http request > EOF", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private DiagnosticsSnapshot CaptureDiagnosticsSnapshot()
    {
        lock (_diagnosticsSync)
        {
            return new DiagnosticsSnapshot(
                ConnectTimestamp: _lastConnectTimestamp,
                XrayVersion: _lastXrayVersion,
                ProbeResult: _lastProbeResult,
                ProxyOptions: _lastProxyOptions,
                SystemProxyRequested: _lastSystemProxyRequested,
                SystemProxyApplied: _lastSystemProxyApplied,
                KeepXrayRunningAfterFailedProbe: KeepXrayRunningAfterFailedProbe,
                XrayRetainedForDiagnostics: _xrayRetainedForDiagnostics,
                StdOutLines: _xrayStdOutLogLines.ToArray(),
                StdErrLines: _xrayStdErrLogLines.ToArray(),
                SessionLogLines: _sessionLogLines.ToArray());
        }
    }

    private string BuildDiagnosticsSummary(string configPath, DiagnosticsSnapshot snapshot)
    {
        var summary = new StringBuilder();
        summary.AppendLine("Mishon VPN runtime diagnostics");
        summary.AppendLine($"Saved at: {DateTimeOffset.Now:O}");
        summary.AppendLine($"Connect timestamp: {(snapshot.ConnectTimestamp is null ? "(not captured)" : snapshot.ConnectTimestamp.Value.ToString("O"))}");
        summary.AppendLine($"Generated config path: {DisplayValueOrPlaceholder(configPath)}");
        summary.AppendLine($"Xray version: {DisplayValueOrPlaceholder(snapshot.XrayVersion)}");
        summary.AppendLine($"Connection mode: {SelectedConnectionModeText}");
        summary.AppendLine($"Close to tray: {CloseToTray}");
        summary.AppendLine($"System proxy requested: {snapshot.SystemProxyRequested}");
        summary.AppendLine($"System proxy applied: {snapshot.SystemProxyApplied}");
        summary.AppendLine($"Keep Xray running after failed probe: {snapshot.KeepXrayRunningAfterFailedProbe}");
        summary.AppendLine($"Xray retained for diagnostics: {snapshot.XrayRetainedForDiagnostics}");

        if (snapshot.ProxyOptions is not null)
        {
            summary.AppendLine($"Local SOCKS5 port: {snapshot.ProxyOptions.SocksPort}");
            summary.AppendLine($"Local HTTP port: {snapshot.ProxyOptions.HttpPort}");
            summary.AppendLine($"Local SOCKS5 endpoint: {snapshot.ProxyOptions.SocksProxyEndpoint}");
            summary.AppendLine($"Local HTTP endpoint: {snapshot.ProxyOptions.HttpProxyEndpoint}");
        }
        else
        {
            summary.AppendLine("Local proxy ports: (not captured)");
        }

        if (!string.IsNullOrWhiteSpace(CurrentProfile.SourceUri))
        {
            summary.AppendLine($"Profile label: {CurrentProfile.DisplayName}");
            summary.AppendLine($"Remote endpoint: {CurrentProfile.Endpoint.HostPort}");
            summary.AppendLine($"Security: {CurrentProfile.Endpoint.SecurityDisplay}");
            summary.AppendLine($"Flow: {CurrentProfile.Endpoint.FlowDisplay}");
            summary.AppendLine($"SNI: {CurrentProfile.Endpoint.ServerNameIndicationDisplay}");
            summary.AppendLine($"Fingerprint: {CurrentProfile.Endpoint.RealityOptions.FingerprintDisplay}");
            summary.AppendLine($"Short ID: {CurrentProfile.Endpoint.RealityOptions.ShortIdDisplay}");
            summary.AppendLine($"SpiderX: {CurrentProfile.Endpoint.RealityOptions.SpiderXDisplay}");
        }

        summary.AppendLine($"Probe success: {snapshot.ProbeResult?.IsSuccess ?? false}");
        summary.AppendLine($"Probe failure reason: {DisplayValueOrPlaceholder(snapshot.ProbeResult?.FailureReason)}");
        summary.AppendLine(BuildMonitoringSummary());

        return summary.ToString();
    }

    private static string BuildProbeSummary(ConnectionProbeResult? probeResult)
    {
        if (probeResult is null)
        {
            return "No probe result was captured for this session.";
        }

        var summary = new StringBuilder();
        summary.AppendLine($"IsSuccess: {probeResult.IsSuccess}");
        summary.AppendLine($"RemoteEndpointReachable: {probeResult.RemoteEndpointReachable}");
        summary.AppendLine($"SocksInboundReady: {probeResult.SocksInboundReady}");
        summary.AppendLine($"HttpInboundReady: {probeResult.HttpInboundReady}");
        summary.AppendLine($"LocalDnsResolved: {probeResult.LocalDnsResolved}");
        summary.AppendLine($"OutboundIpReachable: {probeResult.OutboundIpReachable}");
        summary.AppendLine($"InternetReachable: {probeResult.InternetReachable}");
        summary.AppendLine($"FailureReason: {DisplayValueOrPlaceholder(probeResult.FailureReason)}");
        summary.AppendLine();
        summary.AppendLine("Probe log:");

        foreach (var line in probeResult.LogLines)
        {
            summary.AppendLine(line);
        }

        return summary.ToString();
    }

    private static string DisplayValueOrPlaceholder(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "(not available)" : value;
    }

    private static string NormalizeUriInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return input
            .Replace(ZeroWidthWrapHint.ToString(), string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Trim();
    }

    private static string FormatUriForEditor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var normalized = NormalizeUriInput(raw);
        return normalized
            .Replace("@", "@" + Environment.NewLine, StringComparison.Ordinal)
            .Replace("?", "?" + Environment.NewLine, StringComparison.Ordinal)
            .Replace("&", "&" + Environment.NewLine, StringComparison.Ordinal)
            .Replace("#", Environment.NewLine + "#", StringComparison.Ordinal);
    }

    private async Task PersistSystemProxyBackupAsync(
        SystemProxyState previousState,
        string mishonEndpoint,
        CancellationToken cancellationToken)
    {
        if (_settingsService is null)
        {
            return;
        }

        var snapshot = await _settingsService.LoadAsync(cancellationToken);

        if (snapshot.PendingSystemProxyRestore || previousState.MatchesEndpoint(mishonEndpoint))
        {
            return;
        }

        snapshot = snapshot with
        {
            PendingSystemProxyRestore = true,
            PreviousSystemProxyEnabled = previousState.IsEnabled,
            PreviousSystemProxyServer = previousState.ProxyServer
        };
        await _settingsService.SaveAsync(snapshot, cancellationToken);
    }

    private async Task<SystemProxyState?> GetPendingSystemProxyRestoreAsync(CancellationToken cancellationToken = default)
    {
        if (_settingsService is null)
        {
            return null;
        }

        var snapshot = await _settingsService.LoadAsync(cancellationToken);
        return snapshot.PendingSystemProxyRestore
            ? new SystemProxyState(snapshot.PreviousSystemProxyEnabled, snapshot.PreviousSystemProxyServer)
            : null;
    }

    private async Task ClearSystemProxyBackupAsync(CancellationToken cancellationToken = default)
    {
        if (_settingsService is null)
        {
            return;
        }

        var snapshot = await _settingsService.LoadAsync(cancellationToken);
        snapshot = snapshot with
        {
            PendingSystemProxyRestore = false,
            PreviousSystemProxyEnabled = false,
            PreviousSystemProxyServer = null
        };
        await _settingsService.SaveAsync(snapshot, cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            PerformExitCleanupAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(8));
        }
        catch
        {
            // Best-effort shutdown on app exit.
        }

        if (_xrayProcessService is not null)
        {
            _xrayProcessService.LogLineReceived -= OnXrayLogLineReceived;
            _xrayProcessService.StateChanged -= OnXrayStateChanged;
        }

        if (_trafficStatsService is not null)
        {
            _trafficStatsService.StatsUpdated -= OnTrafficStatsUpdated;
            _trafficStatsService.DiagnosticLogReceived -= OnTrafficStatsDiagnosticLogReceived;
            _trafficStatsService.StopPolling();
        }

        if (_runtimeFlowMonitorService is not null)
        {
            _runtimeFlowMonitorService.SnapshotUpdated -= OnRuntimeFlowMonitorSnapshotUpdated;
            _runtimeFlowMonitorService.DiagnosticLogReceived -= OnRuntimeFlowMonitorDiagnosticLogReceived;
            _runtimeFlowMonitorService.Stop();
        }

        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = null;
        _xrayRetainedForDiagnostics = false;

        // Persist current settings on exit.
        _ = SaveCurrentSettingsAsync(CancellationToken.None);
    }
}

internal sealed record DiagnosticsSnapshot(
    DateTimeOffset? ConnectTimestamp,
    string XrayVersion,
    ConnectionProbeResult? ProbeResult,
    LocalProxyOptions? ProxyOptions,
    bool SystemProxyRequested,
    bool SystemProxyApplied,
    bool KeepXrayRunningAfterFailedProbe,
    bool XrayRetainedForDiagnostics,
    IReadOnlyList<string> StdOutLines,
    IReadOnlyList<string> StdErrLines,
    IReadOnlyList<string> SessionLogLines);

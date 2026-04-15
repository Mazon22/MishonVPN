using System.Text.Json.Serialization;

namespace VpnClient.Core.Models;

/// <summary>
/// Application-level settings persisted to local AppData.
/// <para>
/// Contains a single active profile (stored as raw VLESS URI + display name),
/// UI preferences, and local proxy configuration.
/// Sensitive values (UUID, public key) are stored in plain text in local app
/// config for simplicity — this is a single-user desktop app. If stronger
/// protection is needed, the URI can be encrypted before persistence.
/// </para>
/// </summary>
public sealed record AppSettingsSnapshot
{
    [JsonConstructor]
    public AppSettingsSnapshot(
        bool useSystemProxy,
        int socksProxyPort,
        int httpProxyPort,
        string? profileName,
        string? profileVlessUri,
        bool closeToTray = true,
        string? connectionMode = null,
        bool pendingSystemProxyRestore = false,
        bool previousSystemProxyEnabled = false,
        string? previousSystemProxyServer = null,
        double? windowWidth = null,
        double? windowHeight = null,
        bool firstRunComplete = false)
    {
        UseSystemProxy = useSystemProxy;
        SocksProxyPort = socksProxyPort;
        HttpProxyPort = httpProxyPort;
        ProfileName = profileName;
        ProfileVlessUri = profileVlessUri;
        CloseToTray = closeToTray;
        ConnectionMode = string.IsNullOrWhiteSpace(connectionMode)
            ? nameof(VpnConnectionMode.Proxy)
            : connectionMode;
        PendingSystemProxyRestore = pendingSystemProxyRestore;
        PreviousSystemProxyEnabled = previousSystemProxyEnabled;
        PreviousSystemProxyServer = previousSystemProxyServer;
        WindowWidth = windowWidth;
        WindowHeight = windowHeight;
        FirstRunComplete = firstRunComplete;
    }

    /// <summary>Whether the user enabled the Windows system proxy toggle.</summary>
    public bool UseSystemProxy { get; init; } = false;

    /// <summary>Local SOCKS5 proxy port for the Xray inbound.</summary>
    public int SocksProxyPort { get; init; } = LocalProxyOptions.Default.SocksPort;

    /// <summary>Local HTTP proxy port for the Xray inbound.</summary>
    public int HttpProxyPort { get; init; } = LocalProxyOptions.Default.HttpPort;

    /// <summary>User-assigned display name for the saved profile.</summary>
    public string? ProfileName { get; init; }

    /// <summary>Full VLESS URI (contains the UUID and all parameters).</summary>
    public string? ProfileVlessUri { get; init; }

    /// <summary>
    /// When true, closing the main window hides the app to the system tray.
    /// </summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>
    /// Selected connection mode persisted as a string for forward-compatible settings files.
    /// </summary>
    public string ConnectionMode { get; init; } = nameof(VpnConnectionMode.Proxy);

    /// <summary>
    /// True while Mishon VPN owns the current WinINET proxy override and still needs to restore the user's previous state.
    /// </summary>
    public bool PendingSystemProxyRestore { get; init; }

    /// <summary>
    /// Previous WinINET ProxyEnable value captured before Mishon VPN changed it.
    /// </summary>
    public bool PreviousSystemProxyEnabled { get; init; }

    /// <summary>
    /// Previous raw WinINET ProxyServer value captured before Mishon VPN changed it.
    /// </summary>
    public string? PreviousSystemProxyServer { get; init; }

    /// <summary>Restored window width, if previously saved.</summary>
    public double? WindowWidth { get; init; }

    /// <summary>Restored window height, if previously saved.</summary>
    public double? WindowHeight { get; init; }

    /// <summary>
    /// Becomes true after the first successful launch completes.
    /// Used to detect first-run for sample profile injection.
    /// </summary>
    public bool FirstRunComplete { get; init; }

    /// <summary>Default settings for a first-run scenario.</summary>
    public static AppSettingsSnapshot Default { get; } = new(
        useSystemProxy: false,
        socksProxyPort: LocalProxyOptions.Default.SocksPort,
        httpProxyPort: LocalProxyOptions.Default.HttpPort,
        profileName: null,
        profileVlessUri: null,
        closeToTray: true,
        connectionMode: nameof(VpnConnectionMode.Proxy),
        pendingSystemProxyRestore: false,
        previousSystemProxyEnabled: false,
        previousSystemProxyServer: null,
        windowWidth: null,
        windowHeight: null,
        firstRunComplete: false);
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using VpnClient.Core.Interfaces;

namespace VpnClient.Infrastructure.Windows;

/// <summary>
/// Windows-specific implementation of <see cref="ISystemProxyService"/>.
/// Uses the WinINET InternetSetOption API to change system proxy settings.
/// <para>
/// Limitations:
/// - Only HTTP proxy is configured. Windows Internet Settings does not support
///   system-wide SOCKS proxy natively via this API.
/// - Changes affect the current user only (HKCU hive).
/// - Some applications (e.g. WinHTTP-based services) use a separate proxy store.
/// - Browser proxy behaviour may vary (e.g. Chrome reads WinINET; Firefox may use
///   its own settings).
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProxyService : ISystemProxyService
{
    private const string InternetSettingsKeyPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings";

    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;
    private const int InternetOptionProxySettingsChanged = 95;

    public bool IsSupported => OperatingSystem.IsWindows();

    public async Task SetEnabledAsync(
        bool enabled,
        string? httpProxyEndpoint = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "System proxy configuration is only supported on Windows.");
        }

        if (enabled && string.IsNullOrWhiteSpace(httpProxyEndpoint))
        {
            throw new ArgumentException(
                "HTTP proxy endpoint must be provided when enabling system proxy.",
                nameof(httpProxyEndpoint));
        }

        await Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteProxySettings(enabled, httpProxyEndpoint);
                cancellationToken.ThrowIfCancellationRequested();
                NotifyWinInetOfChange();
            },
            cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private static void WriteProxySettings(bool enabled, string? httpProxyEndpoint)
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKeyPath, writable: true);

        if (key is null)
        {
            throw new InvalidOperationException(
                $"Could not open registry key HKCU\\{InternetSettingsKeyPath}. " +
                "Proxy settings cannot be modified.");
        }

        if (enabled)
        {
            var proxyServer = BuildProxyServer(httpProxyEndpoint!);
            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", proxyServer, RegistryValueKind.String);
        }
        else
        {
            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            // Leave ProxyServer intact — Windows ignores it when ProxyEnable is 0.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void NotifyWinInetOfChange()
    {
        // Tell WinINET that settings have changed.
        InternetSetOption(
            IntPtr.Zero,
            InternetOptionSettingsChanged,
            IntPtr.Zero,
            0);

        // Broadcast the change to all running applications.
        InternetSetOption(
            IntPtr.Zero,
            InternetOptionRefresh,
            IntPtr.Zero,
            0);

        // Notify that proxy settings specifically have changed (Vista+).
        InternetSetOption(
            IntPtr.Zero,
            InternetOptionProxySettingsChanged,
            IntPtr.Zero,
            0);
    }

    private static string BuildProxyServer(string httpProxyEndpoint) =>
        $"http={httpProxyEndpoint};https={httpProxyEndpoint}";

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(
        IntPtr hInternet,
        int dwOption,
        IntPtr lpBuffer,
        int dwBufferLength);
}

namespace VpnClient.Core.Interfaces;

using VpnClient.Core.Models;

/// <summary>
/// Controls the OS-level system proxy setting.
/// <para>
/// On Windows this uses the WinINET InternetSetOption API to modify
/// the per-machine "ProxyEnable" / "ProxyServer" values under
/// HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings.
/// </para>
/// <para>
/// Only HTTP proxy is set. Windows does not natively route all HTTP
/// traffic through a SOCKS proxy via this API, so the calling code
/// must pass the local HTTP proxy endpoint (e.g. "127.0.0.1:10809").
/// SOCKS is used directly by applications that support it; the system
/// proxy mechanism is HTTP-only.
/// </para>
/// </summary>
public interface ISystemProxyService
{
    bool IsSupported { get; }

    /// <summary>
    /// Enables or disables the system HTTP proxy.
    /// </summary>
    /// <param name="enabled">True to enable, false to disable.</param>
    /// <param name="httpProxyEndpoint">
    /// The HTTP proxy endpoint in "host:port" format (e.g. "127.0.0.1:10809").
    /// Required when <paramref name="enabled"/> is true; ignored when false.
    /// </param>
    /// <param name="cancellationToken"></param>
    Task SetEnabledAsync(
        bool enabled,
        string? httpProxyEndpoint = null,
        CancellationToken cancellationToken = default);

    Task<SystemProxyState> GetCurrentAsync(CancellationToken cancellationToken = default);

    Task SetStateAsync(SystemProxyState state, CancellationToken cancellationToken = default);
}

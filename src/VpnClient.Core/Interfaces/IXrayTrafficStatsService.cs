using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

/// <summary>
/// Provides real-time traffic statistics from the Xray process.
/// </summary>
public interface IXrayTrafficStatsService
{
    /// <summary>
    /// Total bytes uploaded (sent from client to server) since the session started.
    /// </summary>
    long UploadBytes { get; }

    /// <summary>
    /// Total bytes downloaded (received from server) since the session started.
    /// </summary>
    long DownloadBytes { get; }

    /// <summary>
    /// Current upload speed in bytes per second.
    /// </summary>
    double UploadBytesPerSecond { get; }

    /// <summary>
    /// Current download speed in bytes per second.
    /// </summary>
    double DownloadBytesPerSecond { get; }

    /// <summary>
    /// Starts polling traffic statistics from Xray at the specified interval.
    /// </summary>
    void StartPolling(
        TimeSpan interval,
        VpnConnectionMode connectionMode,
        string? tunAdapterName = null,
        int? tunAdapterInterfaceIndex = null);

    /// <summary>
    /// Stops polling traffic statistics.
    /// </summary>
    void StopPolling();

    /// <summary>
    /// Resets the statistics counters to zero.
    /// </summary>
    void Reset();

    /// <summary>
    /// Raised when new statistics are available.
    /// </summary>
    event Action? StatsUpdated;

    /// <summary>
    /// Raised when the traffic source changes state or emits diagnostics.
    /// </summary>
    event Action<string>? DiagnosticLogReceived;
}

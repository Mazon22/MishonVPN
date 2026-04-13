using System.Text.Json;
using VpnClient.Core.Configuration;
using VpnClient.Core.Interfaces;

namespace VpnClient.Infrastructure.Services;

/// <summary>
/// Polls Xray metrics expvars to retrieve real-time traffic statistics for the current session.
/// </summary>
public sealed class XrayTrafficStatsService : IXrayTrafficStatsService, IDisposable
{
    private static readonly Uri MetricsVarsUri = new(XrayRuntimeDefaults.MetricsVarsUrl);
    private static readonly string[] TrackedInboundTags =
    [
        XrayRuntimeDefaults.SocksInboundTag,
        XrayRuntimeDefaults.HttpInboundTag
    ];

    private readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly object _lock = new();

    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;
    private long _uploadBytes;
    private long _downloadBytes;
    private double _uploadBytesPerSecond;
    private double _downloadBytesPerSecond;
    private long _baselineUploadBytes;
    private long _baselineDownloadBytes;
    private long _lastSampleUploadBytes;
    private long _lastSampleDownloadBytes;
    private DateTimeOffset? _lastSampleTimestamp;
    private bool _baselinePending = true;
    private bool _hasReportedSourceReady;
    private bool _lastPollFailed;
    private string? _lastFailureMessage;

    public long UploadBytes
    {
        get
        {
            lock (_lock)
            {
                return _uploadBytes;
            }
        }
    }

    public long DownloadBytes
    {
        get
        {
            lock (_lock)
            {
                return _downloadBytes;
            }
        }
    }

    public double UploadBytesPerSecond
    {
        get
        {
            lock (_lock)
            {
                return _uploadBytesPerSecond;
            }
        }
    }

    public double DownloadBytesPerSecond
    {
        get
        {
            lock (_lock)
            {
                return _downloadBytesPerSecond;
            }
        }
    }

    public event Action? StatsUpdated;

    public event Action<string>? DiagnosticLogReceived;

    public void StartPolling(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "Polling interval must be positive.");
        }

        StopPolling();

        ResetCoreState(raiseUpdatedEvent: false);
        EmitDiagnostic($"[stats] Traffic stats source initialized: Xray metrics expvars at {MetricsVarsUri}.");

        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            _pollingCts = cts;
        }

        _pollingTask = Task.Run(() => PollLoopAsync(interval, cts.Token));
        EmitDiagnostic($"[stats] Traffic polling started with interval {interval.TotalSeconds:0.##}s.");
    }

    public void StopPolling()
    {
        CancellationTokenSource? cts;
        bool hadActivePolling;

        lock (_lock)
        {
            cts = _pollingCts;
            hadActivePolling = cts is not null;
            _pollingCts = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Best-effort cancellation.
            }
            finally
            {
                cts.Dispose();
            }
        }

        lock (_lock)
        {
            _uploadBytesPerSecond = 0;
            _downloadBytesPerSecond = 0;
            _lastSampleTimestamp = null;
        }

        if (hadActivePolling)
        {
            EmitDiagnostic("[stats] Traffic polling stopped.");
            StatsUpdated?.Invoke();
        }
    }

    public void Reset()
    {
        ResetCoreState(raiseUpdatedEvent: true);
        EmitDiagnostic("[stats] Session counters reset.");
    }

    public void Dispose()
    {
        StopPolling();
        _httpClient.Dispose();
    }

    private async Task PollLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            await PollOnceAsync(cancellationToken);

            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await PollOnceAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during shutdown.
        }
    }

    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(MetricsVarsUri, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!TryReadTrafficCounters(document.RootElement, out var rawUploadBytes, out var rawDownloadBytes))
            {
                HandlePollFailure("Xray metrics endpoint returned no tracked inbound or proxy outbound counters.");
                return;
            }

            ApplySample(rawUploadBytes, rawDownloadBytes, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            HandlePollFailure(exception.Message);
        }
    }

    private void ApplySample(long rawUploadBytes, long rawDownloadBytes, DateTimeOffset sampleTimestamp)
    {
        bool sourceReadyMessageNeeded = false;
        bool recoveryMessageNeeded = false;
        long sessionUploadBytes;
        long sessionDownloadBytes;
        double uploadRate;
        double downloadRate;

        lock (_lock)
        {
            if (_baselinePending)
            {
                _baselineUploadBytes = rawUploadBytes;
                _baselineDownloadBytes = rawDownloadBytes;
                _baselinePending = false;
                _lastSampleUploadBytes = 0;
                _lastSampleDownloadBytes = 0;
                _lastSampleTimestamp = sampleTimestamp;
                _uploadBytes = 0;
                _downloadBytes = 0;
                _uploadBytesPerSecond = 0;
                _downloadBytesPerSecond = 0;
            }
            else
            {
                sessionUploadBytes = Math.Max(0, rawUploadBytes - _baselineUploadBytes);
                sessionDownloadBytes = Math.Max(0, rawDownloadBytes - _baselineDownloadBytes);

                uploadRate = 0;
                downloadRate = 0;

                if (_lastSampleTimestamp is { } lastTimestamp)
                {
                    var elapsedSeconds = Math.Max(0.001, (sampleTimestamp - lastTimestamp).TotalSeconds);
                    uploadRate = Math.Max(0, sessionUploadBytes - _lastSampleUploadBytes) / elapsedSeconds;
                    downloadRate = Math.Max(0, sessionDownloadBytes - _lastSampleDownloadBytes) / elapsedSeconds;
                }

                _uploadBytes = sessionUploadBytes;
                _downloadBytes = sessionDownloadBytes;
                _uploadBytesPerSecond = uploadRate;
                _downloadBytesPerSecond = downloadRate;
                _lastSampleUploadBytes = sessionUploadBytes;
                _lastSampleDownloadBytes = sessionDownloadBytes;
                _lastSampleTimestamp = sampleTimestamp;
            }

            if (!_hasReportedSourceReady)
            {
                _hasReportedSourceReady = true;
                sourceReadyMessageNeeded = true;
            }

            if (_lastPollFailed)
            {
                _lastPollFailed = false;
                _lastFailureMessage = null;
                recoveryMessageNeeded = true;
            }
        }

        if (sourceReadyMessageNeeded)
        {
            EmitDiagnostic("[stats] Traffic stats source is reporting counters from Xray metrics.");
        }

        if (recoveryMessageNeeded)
        {
            EmitDiagnostic("[stats] Traffic polling recovered after a temporary metrics read failure.");
        }

        StatsUpdated?.Invoke();
    }

    private void HandlePollFailure(string failureMessage)
    {
        bool shouldLog;

        lock (_lock)
        {
            shouldLog = !_lastPollFailed || !string.Equals(_lastFailureMessage, failureMessage, StringComparison.Ordinal);
            _lastPollFailed = true;
            _lastFailureMessage = failureMessage;
            _uploadBytesPerSecond = 0;
            _downloadBytesPerSecond = 0;
        }

        if (shouldLog)
        {
            EmitDiagnostic($"[stats] WARNING: Traffic polling failed: {failureMessage}");
        }

        StatsUpdated?.Invoke();
    }

    private void ResetCoreState(bool raiseUpdatedEvent)
    {
        lock (_lock)
        {
            _uploadBytes = 0;
            _downloadBytes = 0;
            _uploadBytesPerSecond = 0;
            _downloadBytesPerSecond = 0;
            _baselineUploadBytes = 0;
            _baselineDownloadBytes = 0;
            _lastSampleUploadBytes = 0;
            _lastSampleDownloadBytes = 0;
            _lastSampleTimestamp = null;
            _baselinePending = true;
            _hasReportedSourceReady = false;
            _lastPollFailed = false;
            _lastFailureMessage = null;
        }

        if (raiseUpdatedEvent)
        {
            StatsUpdated?.Invoke();
        }
    }

    private static bool TryReadTrafficCounters(
        JsonElement rootElement,
        out long uploadBytes,
        out long downloadBytes)
    {
        uploadBytes = 0;
        downloadBytes = 0;

        if (!rootElement.TryGetProperty("stats", out var statsElement))
        {
            return false;
        }

        var hasInboundCounters = TryReadInboundCounters(statsElement, out uploadBytes, out downloadBytes);
        if (hasInboundCounters)
        {
            return true;
        }

        return TryReadProxyOutboundCounters(statsElement, out uploadBytes, out downloadBytes);
    }

    private static bool TryReadInboundCounters(
        JsonElement statsElement,
        out long uploadBytes,
        out long downloadBytes)
    {
        uploadBytes = 0;
        downloadBytes = 0;

        if (!statsElement.TryGetProperty("inbound", out var inboundElement))
        {
            return false;
        }

        var found = false;
        foreach (var tag in TrackedInboundTags)
        {
            if (!inboundElement.TryGetProperty(tag, out var inboundTagElement))
            {
                continue;
            }

            found = true;

            if (inboundTagElement.TryGetProperty("uplink", out var uplinkElement)
                && uplinkElement.TryGetInt64(out var uplink))
            {
                uploadBytes += uplink;
            }

            if (inboundTagElement.TryGetProperty("downlink", out var downlinkElement)
                && downlinkElement.TryGetInt64(out var downlink))
            {
                downloadBytes += downlink;
            }
        }

        return found;
    }

    private static bool TryReadProxyOutboundCounters(
        JsonElement statsElement,
        out long uploadBytes,
        out long downloadBytes)
    {
        uploadBytes = 0;
        downloadBytes = 0;

        if (!statsElement.TryGetProperty("outbound", out var outboundElement)
            || !outboundElement.TryGetProperty(XrayRuntimeDefaults.ProxyOutboundTag, out var proxyElement))
        {
            return false;
        }

        if (proxyElement.TryGetProperty("uplink", out var uplinkElement)
            && uplinkElement.TryGetInt64(out var uplink))
        {
            uploadBytes = uplink;
        }

        if (proxyElement.TryGetProperty("downlink", out var downlinkElement)
            && downlinkElement.TryGetInt64(out var downlink))
        {
            downloadBytes = downlink;
        }

        return true;
    }

    private void EmitDiagnostic(string message)
    {
        DiagnosticLogReceived?.Invoke(message);
    }
}

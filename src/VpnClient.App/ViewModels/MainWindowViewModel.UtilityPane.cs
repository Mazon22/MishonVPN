using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.App.Models;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

public partial class MainWindowViewModel
{
    private const int MaxRuntimeConnections = 80;
    private const int MaxTrafficHistoryPoints = 120;
    private static readonly TimeSpan RuntimeConnectionTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RuntimeProcessCorrelationWindow = TimeSpan.FromSeconds(2);

    private static readonly Regex ConnectHostRegex = new(@"Host \[(?<dest>[^\]]+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SniffedDomainRegex = new(@"sniffed domain:\s+(?<dest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AcceptedRegex = new(@"accepted\s+(?<dest>(?://)?\S+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TunnelingRegex = new(@"tunneling request to\s+(?<dest>\S+)\s+via", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OutboundConnectionRegex = new(@"outbound connection to\s+(?<dest>\S+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex InboundToRegex = new(@"inbound connection from\s+\S+\s+to\s+(?<dest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ProcessPathRegex = new(@"found process path:\s+(?<path>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly object _runtimeConnectionsSync = new();
    private readonly Dictionary<string, RuntimeConnectionSnapshot> _runtimeConnections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<TrafficHistoryPoint> _trafficHistory = new();
    private bool _runtimeConnectionsRefreshPending;
    private string _pendingRuntimeProcessName = string.Empty;
    private DateTimeOffset _pendingRuntimeProcessTimestamp = DateTimeOffset.MinValue;

    public ObservableCollection<RuntimeConnectionRow> RuntimeConnections { get; } = new();

    private IReadOnlyList<TrafficHistoryPoint> _trafficGraphSamples = Array.Empty<TrafficHistoryPoint>();
    private string _trafficGraphTopScaleText = "1 KB/s";
    private string _trafficGraphMidScaleText = "0.5 KB/s";

    public IReadOnlyList<TrafficHistoryPoint> TrafficGraphSamples
    {
        get => _trafficGraphSamples;
        private set => SetProperty(ref _trafficGraphSamples, value);
    }

    public string TrafficGraphTopScaleText
    {
        get => _trafficGraphTopScaleText;
        private set => SetProperty(ref _trafficGraphTopScaleText, value);
    }

    public string TrafficGraphMidScaleText
    {
        get => _trafficGraphMidScaleText;
        private set => SetProperty(ref _trafficGraphMidScaleText, value);
    }

    public bool HasRuntimeConnections => RuntimeConnections.Count > 0;

    public bool HasNoRuntimeConnections => !HasRuntimeConnections;

    private void CaptureRuntimeConnectionFromXrayLog(string message)
    {
        if (_runtimeFlowMonitorService?.IsRunning == true)
        {
            _runtimeFlowMonitorService.ProcessXrayRuntimeLogLine(message);
            return;
        }

        if (!message.StartsWith("[out] ", StringComparison.Ordinal))
        {
            return;
        }

        var xrayLine = message["[out] ".Length..];
        var now = DateTimeOffset.Now;
        var destination = TryExtractDestination(xrayLine);
        var processName = TryExtractProcessName(xrayLine);
        var outbound = TryExtractOutbound(xrayLine);
        var protocol = ResolveProtocol(destination, xrayLine);

        if (string.IsNullOrWhiteSpace(destination) && string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        lock (_runtimeConnectionsSync)
        {
            if (!string.IsNullOrWhiteSpace(processName))
            {
                _pendingRuntimeProcessName = processName;
                _pendingRuntimeProcessTimestamp = now;

                foreach (var recentSnapshot in _runtimeConnections.Values
                             .Where(snapshot => IsPlaceholder(snapshot.ProcessName)
                                 && now - snapshot.LastSeenUtc <= RuntimeProcessCorrelationWindow)
                             .OrderByDescending(snapshot => snapshot.LastSeenUtc)
                             .Take(8))
                {
                    recentSnapshot.ProcessName = processName;
                }
            }

            if (string.IsNullOrWhiteSpace(destination))
            {
                ScheduleRuntimeConnectionsRefresh();
                return;
            }

            var connectionKey = NormalizeDestination(destination);
            if (!_runtimeConnections.TryGetValue(connectionKey, out var snapshot))
            {
                snapshot = new RuntimeConnectionSnapshot();
                _runtimeConnections[connectionKey] = snapshot;
            }

            snapshot.Destination = destination;

            if (!string.IsNullOrWhiteSpace(processName))
            {
                snapshot.ProcessName = processName;
            }
            else if (IsPlaceholder(snapshot.ProcessName)
                     && !string.IsNullOrWhiteSpace(_pendingRuntimeProcessName)
                     && now - _pendingRuntimeProcessTimestamp <= RuntimeProcessCorrelationWindow)
            {
                snapshot.ProcessName = _pendingRuntimeProcessName;
            }

            if (!string.IsNullOrWhiteSpace(protocol))
            {
                snapshot.Protocol = protocol;
            }

            if (!string.IsNullOrWhiteSpace(outbound))
            {
                snapshot.Outbound = outbound;
            }

            snapshot.ActivityEvents++;
            snapshot.LastSeenUtc = now;
            snapshot.TrafficText = snapshot.ActivityEvents == 1
                ? "1 event"
                : $"{snapshot.ActivityEvents} events";
        }

        ScheduleRuntimeConnectionsRefresh();
    }

    private void RefreshRuntimeConnectionsFromMonitor()
    {
        if (_runtimeFlowMonitorService?.IsRunning != true)
        {
            return;
        }

        var snapshots = _runtimeFlowMonitorService.GetSnapshots();

        RuntimeConnections.Clear();
        foreach (var snapshot in snapshots.Take(MaxRuntimeConnections))
        {
            RuntimeConnections.Add(new RuntimeConnectionRow
            {
                Destination = snapshot.DestinationDisplay,
                ProcessName = snapshot.ProcessName,
                Protocol = snapshot.Protocol,
                Outbound = snapshot.Outbound,
                TrafficText = FormatConnectionTraffic(snapshot.Traffic),
                LastSeenUtc = snapshot.LastSeenUtc
            });
        }

        OnPropertyChanged(nameof(HasRuntimeConnections));
        OnPropertyChanged(nameof(HasNoRuntimeConnections));
    }

    private void StartRuntimeConnectionsMonitoring()
    {
        if (_runtimeFlowMonitorService is null || _lastStartedConnectionMode != VpnConnectionMode.Tun)
        {
            return;
        }

        var adapterName = string.IsNullOrWhiteSpace(_activeTunAdapterName)
            ? VpnClient.Core.Configuration.XrayRuntimeDefaults.TunAdapterName
            : _activeTunAdapterName;

        var result = _runtimeFlowMonitorService.StartTunSession(new TunRuntimeFlowOptions(
            AdapterName: adapterName,
            AdapterInterfaceIndex: _activeTunAdapterInterfaceIndex));

        if (!result.IsSuccess)
        {
            AppendLog($"[flows] WARNING: Exact TUN connection monitoring is unavailable: {DisplayValueOrPlaceholder(result.FailureReason)}");
            return;
        }

        RefreshRuntimeConnectionsFromMonitor();
    }

    private void StopRuntimeConnectionsMonitoring()
    {
        _runtimeFlowMonitorService?.Stop();
    }

    private void ScheduleRuntimeConnectionsRefresh()
    {
        lock (_runtimeConnectionsSync)
        {
            if (_runtimeConnectionsRefreshPending)
            {
                return;
            }

            _runtimeConnectionsRefreshPending = true;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRuntimeConnectionsView);
    }

    private void RefreshRuntimeConnectionsView()
    {
        List<RuntimeConnectionRow> rows;

        lock (_runtimeConnectionsSync)
        {
            var expirationThreshold = DateTimeOffset.Now - RuntimeConnectionTtl;
            var expiredKeys = _runtimeConnections
                .Where(pair => pair.Value.LastSeenUtc < expirationThreshold)
                .Select(pair => pair.Key)
                .ToArray();

            foreach (var expiredKey in expiredKeys)
            {
                _runtimeConnections.Remove(expiredKey);
            }

            rows = _runtimeConnections
                .OrderByDescending(pair => pair.Value.LastSeenUtc)
                .Take(MaxRuntimeConnections)
                .Select(pair => new RuntimeConnectionRow
                {
                    Destination = pair.Value.Destination,
                    ProcessName = pair.Value.ProcessName,
                    Protocol = pair.Value.Protocol,
                    Outbound = pair.Value.Outbound,
                    TrafficText = pair.Value.TrafficText,
                    LastSeenUtc = pair.Value.LastSeenUtc
                })
                .ToList();

            _runtimeConnectionsRefreshPending = false;
        }

        RuntimeConnections.Clear();
        foreach (var row in rows)
        {
            RuntimeConnections.Add(row);
        }

        OnPropertyChanged(nameof(HasRuntimeConnections));
        OnPropertyChanged(nameof(HasNoRuntimeConnections));
    }

    private void ResetUtilityPaneState()
    {
        StopRuntimeConnectionsMonitoring();

        lock (_runtimeConnectionsSync)
        {
            _runtimeConnections.Clear();
            _trafficHistory.Clear();
            _runtimeConnectionsRefreshPending = false;
            _pendingRuntimeProcessName = string.Empty;
            _pendingRuntimeProcessTimestamp = DateTimeOffset.MinValue;
        }

        _runtimeFlowMonitorService?.Reset();
        RuntimeConnections.Clear();
        TrafficGraphSamples = Array.Empty<TrafficHistoryPoint>();
        TrafficGraphTopScaleText = "1 KB/s";
        TrafficGraphMidScaleText = "0.5 KB/s";
        OnPropertyChanged(nameof(HasRuntimeConnections));
        OnPropertyChanged(nameof(HasNoRuntimeConnections));
    }

    private void AppendTrafficHistorySample(double downloadBytesPerSecond, double uploadBytesPerSecond)
    {
        lock (_runtimeConnectionsSync)
        {
            _trafficHistory.Enqueue(new TrafficHistoryPoint(
                Timestamp: DateTimeOffset.Now,
                DownloadBytesPerSecond: Math.Max(0, downloadBytesPerSecond),
                UploadBytesPerSecond: Math.Max(0, uploadBytesPerSecond)));

            while (_trafficHistory.Count > MaxTrafficHistoryPoints)
            {
                _trafficHistory.Dequeue();
            }
        }

        RefreshTrafficGraph();
    }

    private void RefreshTrafficGraph()
    {
        TrafficHistoryPoint[] points;
        lock (_runtimeConnectionsSync)
        {
            points = _trafficHistory.ToArray();
        }

        TrafficGraphSamples = points;

        if (points.Length == 0)
        {
            TrafficGraphTopScaleText = "1 KB/s";
            TrafficGraphMidScaleText = "0.5 KB/s";
            return;
        }

        var topScale = RoundTrafficScale(points
            .SelectMany(point => new[] { point.DownloadBytesPerSecond, point.UploadBytesPerSecond })
            .DefaultIfEmpty(1024)
            .Max());

        TrafficGraphTopScaleText = FormatBytesPerSecond(topScale);
        TrafficGraphMidScaleText = FormatBytesPerSecond(topScale / 2.0);
    }

    private static double RoundTrafficScale(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return 1024;
        }

        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(bytesPerSecond)));
        var normalized = bytesPerSecond / magnitude;
        var rounded = normalized switch
        {
            <= 1 => 1,
            <= 2 => 2,
            <= 5 => 5,
            _ => 10
        };

        return Math.Max(1024, rounded * magnitude);
    }

    private static string FormatConnectionTraffic(RuntimeFlowTraffic traffic)
    {
        return $"{FormatBinaryBytes(traffic.UploadBytes)}↑ {FormatBinaryBytes(traffic.DownloadBytes)}↓";
    }

    private static string FormatBinaryBytes(long bytes)
    {
        var value = Math.Max(0, bytes);
        if (value < 1024)
        {
            return $"{value} B";
        }

        if (value < 1024 * 1024)
        {
            return $"{value / 1024d:0.##} KiB";
        }

        if (value < 1024L * 1024 * 1024)
        {
            return $"{value / (1024d * 1024d):0.##} MiB";
        }

        return $"{value / (1024d * 1024d * 1024d):0.##} GiB";
    }

    private static string TryExtractDestination(string xrayLine)
    {
        foreach (var regex in new[]
                 {
                     ConnectHostRegex,
                     SniffedDomainRegex,
                     AcceptedRegex,
                     TunnelingRegex,
                     OutboundConnectionRegex,
                     InboundToRegex
                 })
        {
            var match = regex.Match(xrayLine);
            if (!match.Success)
            {
                continue;
            }

            var raw = match.Groups["dest"].Value.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            return NormalizeDestination(raw);
        }

        return string.Empty;
    }

    private static string NormalizeDestination(string destination)
    {
        var value = destination.Trim();
        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        if (value.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("udp:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[4..];
        }

        return value;
    }

    private static string TryExtractProcessName(string xrayLine)
    {
        var match = ProcessPathRegex.Match(xrayLine);
        if (!match.Success)
        {
            return string.Empty;
        }

        var path = match.Groups["path"].Value.Trim();
        return string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path);
    }

    private static string TryExtractOutbound(string xrayLine)
    {
        if (xrayLine.Contains(">> proxy", StringComparison.OrdinalIgnoreCase)
            || xrayLine.Contains("[proxy]", StringComparison.OrdinalIgnoreCase)
            || xrayLine.Contains(" via ", StringComparison.OrdinalIgnoreCase))
        {
            return "proxy";
        }

        if (xrayLine.Contains(">> direct", StringComparison.OrdinalIgnoreCase)
            || xrayLine.Contains("[direct]", StringComparison.OrdinalIgnoreCase))
        {
            return "direct";
        }

        return "-";
    }

    private static string ResolveProtocol(string destination, string xrayLine)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            return xrayLine.Contains("udp:", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp";
        }

        if (destination.EndsWith(":443", StringComparison.OrdinalIgnoreCase))
        {
            return "tcp (tls)";
        }

        if (xrayLine.Contains("udp:", StringComparison.OrdinalIgnoreCase))
        {
            return "udp";
        }

        return "tcp";
    }

    private static bool IsPlaceholder(string value)
    {
        return string.IsNullOrWhiteSpace(value) || value == "-";
    }

    private sealed class RuntimeConnectionSnapshot
    {
        public string Destination { get; set; } = "-";

        public string ProcessName { get; set; } = "-";

        public string Protocol { get; set; } = "-";

        public string Outbound { get; set; } = "-";

        public string TrafficText { get; set; } = "--";

        public int ActivityEvents { get; set; }

        public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.MinValue;
    }
}

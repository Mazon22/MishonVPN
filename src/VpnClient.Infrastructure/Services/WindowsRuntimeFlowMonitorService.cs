using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

public sealed class WindowsRuntimeFlowMonitorService : IRuntimeFlowMonitorService, IDisposable
{
    private static readonly Regex ConnectionIdRegex = new(@"\[Info\]\s+\[(?<id>\d+)\]", RegexOptions.Compiled);
    private static readonly Regex ConnectHostRegex = new(@"Host \[(?<dest>[^\]]+)\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SniffedDomainRegex = new(@"sniffed domain:\s+(?<dest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AcceptedRegex = new(@"accepted\s+(?<dest>(?://)?\S+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TunnelingRegex = new(@"tunneling request to\s+(?<dest>\S+)\s+via", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OutboundConnectionRegex = new(@"outbound connection to\s+(?<dest>\S+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly TimeSpan FlowTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(500);

    private readonly object _sync = new();
    private readonly Dictionary<string, RuntimeFlowState> _flows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FlowMetadata> _metadataByDestination = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FlowMetadata> _metadataByConnectionId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _processNameCache = new();

    private TraceEventSession? _session;
    private CancellationTokenSource? _cts;
    private Task? _sessionTask;
    private Task? _publishTask;
    private bool _disposed;
    private bool _dirty;

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _session is not null;
            }
        }
    }

    public event Action? SnapshotUpdated;

    public event Action<string>? DiagnosticLogReceived;

    public RuntimeFlowMonitorStartResult StartTunSession(TunRuntimeFlowOptions options)
    {
        Stop();
        Reset();

        if (!OperatingSystem.IsWindows())
        {
            return new RuntimeFlowMonitorStartResult(false, "Exact runtime flow monitoring is only supported on Windows.");
        }

        if (TraceEventSession.IsElevated() != true)
        {
            return new RuntimeFlowMonitorStartResult(false, "Exact runtime flow monitoring requires Administrator rights on Windows.");
        }

        var sessionName = $"MishonVPN.RuntimeFlows.{Environment.ProcessId}.{Guid.NewGuid():N}";

        try
        {
            var session = new TraceEventSession(sessionName, TraceEventSessionOptions.Create | TraceEventSessionOptions.NoRestartOnCreate)
            {
                StopOnDispose = true,
                BufferSizeMB = 32
            };

            if (!session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP, KernelTraceEventParser.Keywords.None))
            {
                session.Dispose();
                return new RuntimeFlowMonitorStartResult(false, "Windows did not allow Mishon VPN to enable kernel network tracing.");
            }

            var source = session.Source;
            var parser = new KernelTraceEventParser(source);
            parser.TcpIpSend += OnTcpIpSend;
            parser.TcpIpRecv += OnTcpIpRecv;
            parser.TcpIpSendIPV6 += OnTcpIpSendV6;
            parser.TcpIpRecvIPV6 += OnTcpIpRecvV6;
            parser.UdpIpSend += OnUdpIpSend;
            parser.UdpIpRecv += OnUdpIpRecv;
            parser.UdpIpSendIPV6 += OnUdpIpSendV6;
            parser.UdpIpRecvIPV6 += OnUdpIpRecvV6;

            var cts = new CancellationTokenSource();
            var sessionTask = Task.Run(() => ProcessSession(source, cts.Token), cts.Token);
            var publishTask = Task.Run(() => PublishLoopAsync(cts.Token), cts.Token);

            lock (_sync)
            {
                _session = session;
                _cts = cts;
                _sessionTask = sessionTask;
                _publishTask = publishTask;
            }

            EmitDiagnostic("[flows] Exact TUN connection monitoring started using Windows kernel network events.");
            return new RuntimeFlowMonitorStartResult(true);
        }
        catch (Exception exception)
        {
            EmitDiagnostic($"[flows] WARNING: Could not start exact TUN connection monitoring: {exception.Message}");
            Stop();
            return new RuntimeFlowMonitorStartResult(false, exception.Message);
        }
    }

    public void ProcessXrayRuntimeLogLine(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || !message.StartsWith("[out] ", StringComparison.Ordinal))
        {
            return;
        }

        var line = message["[out] ".Length..];
        var connectionId = TryExtractConnectionId(line);
        var destination = TryExtractDestination(line);
        var outbound = TryExtractOutbound(line);
        var sniffedDomain = TryExtractSniffedDomain(line);

        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(connectionId))
            {
                if (!_metadataByConnectionId.TryGetValue(connectionId, out var connectionMetadata))
                {
                    connectionMetadata = new FlowMetadata();
                    _metadataByConnectionId[connectionId] = connectionMetadata;
                }

                if (!string.IsNullOrWhiteSpace(sniffedDomain))
                {
                    connectionMetadata.DomainAlias = sniffedDomain;
                }

                if (!string.IsNullOrWhiteSpace(outbound))
                {
                    connectionMetadata.Outbound = outbound;
                }

                if (!string.IsNullOrWhiteSpace(destination))
                {
                    connectionMetadata.Destination = destination;
                    _metadataByDestination[destination] = connectionMetadata.Clone();
                    ApplyMetadataToExistingFlowLocked(destination, connectionMetadata);
                }
            }
            else if (!string.IsNullOrWhiteSpace(destination))
            {
                if (!_metadataByDestination.TryGetValue(destination, out var destinationMetadata))
                {
                    destinationMetadata = new FlowMetadata();
                    _metadataByDestination[destination] = destinationMetadata;
                }

                if (!string.IsNullOrWhiteSpace(sniffedDomain))
                {
                    destinationMetadata.DomainAlias = sniffedDomain;
                }

                if (!string.IsNullOrWhiteSpace(outbound))
                {
                    destinationMetadata.Outbound = outbound;
                }

                ApplyMetadataToExistingFlowLocked(destination, destinationMetadata);
            }

            _dirty = true;
        }
    }

    public IReadOnlyList<RuntimeFlowSnapshot> GetSnapshots()
    {
        lock (_sync)
        {
            PruneExpiredFlowsLocked(DateTimeOffset.UtcNow);

            return _flows.Values
                .OrderByDescending(flow => flow.LastSeenUtc)
                .ThenByDescending(flow => flow.UploadBytes + flow.DownloadBytes)
                .Select(flow => new RuntimeFlowSnapshot(
                    FlowKey: flow.FlowKey,
                    DestinationDisplay: flow.DestinationDisplay,
                    ProcessName: flow.ProcessName,
                    Protocol: flow.Protocol,
                    Outbound: flow.Outbound,
                    Traffic: new RuntimeFlowTraffic(flow.UploadBytes, flow.DownloadBytes),
                    LastSeenUtc: flow.LastSeenUtc))
                .ToArray();
        }
    }

    public void Stop()
    {
        TraceEventSession? session;
        CancellationTokenSource? cts;
        Task? sessionTask;
        Task? publishTask;

        lock (_sync)
        {
            session = _session;
            cts = _cts;
            sessionTask = _sessionTask;
            publishTask = _publishTask;
            _session = null;
            _cts = null;
            _sessionTask = null;
            _publishTask = null;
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
        }

        try
        {
            session?.Stop(true);
        }
        catch
        {
            // Best-effort session shutdown.
        }

        try
        {
            sessionTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Best-effort wait.
        }

        try
        {
            publishTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Best-effort wait.
        }

        cts?.Dispose();
        session?.Dispose();
    }

    public void Reset()
    {
        lock (_sync)
        {
            _flows.Clear();
            _metadataByDestination.Clear();
            _metadataByConnectionId.Clear();
            _processNameCache.Clear();
            _dirty = true;
        }

        SnapshotUpdated?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void ProcessSession(Microsoft.Diagnostics.Tracing.ETWTraceEventSource source, CancellationToken cancellationToken)
    {
        try
        {
            source.Process();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            EmitDiagnostic($"[flows] WARNING: Windows kernel network tracing stopped unexpectedly: {exception.Message}");
        }
        finally
        {
            try
            {
                source.Dispose();
            }
            catch
            {
                // Best-effort dispose.
            }
        }
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PublishInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                bool shouldPublish;

                lock (_sync)
                {
                    PruneExpiredFlowsLocked(DateTimeOffset.UtcNow);
                    shouldPublish = _dirty;
                    _dirty = false;
                }

                if (shouldPublish)
                {
                    SnapshotUpdated?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected during shutdown.
        }
    }

    private void OnTcpIpSend(TcpIpSendTraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "tcp", data.daddr, data.dport, data.size, isUpload: true);

    private void OnTcpIpRecv(TcpIpTraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "tcp", data.saddr, data.sport, data.size, isUpload: false);

    private void OnTcpIpSendV6(TcpIpV6SendTraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "tcp", data.daddr, data.dport, data.size, isUpload: true);

    private void OnTcpIpRecvV6(TcpIpV6TraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "tcp", data.saddr, data.sport, data.size, isUpload: false);

    private void OnUdpIpSend(UdpIpTraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "udp", data.daddr, data.dport, data.size, isUpload: true);

    private void OnUdpIpRecv(UdpIpTraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "udp", data.saddr, data.sport, data.size, isUpload: false);

    private void OnUdpIpSendV6(UpdIpV6TraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "udp", data.daddr, data.dport, data.size, isUpload: true);

    private void OnUdpIpRecvV6(UpdIpV6TraceData data)
        => RecordTraffic(data.ProcessID, ResolveProcessName(data.ProcessID), "udp", data.saddr, data.sport, data.size, isUpload: false);

    private void RecordTraffic(
        int processId,
        string processName,
        string protocol,
        IPAddress? remoteAddress,
        int remotePort,
        int bytes,
        bool isUpload)
    {
        if (processId <= 0
            || bytes <= 0
            || remoteAddress is null
            || ShouldIgnoreProcess(processName)
            || !ShouldTrackRemoteAddress(remoteAddress))
        {
            return;
        }

        var destination = NormalizeDestination(remoteAddress, remotePort);
        var flowKey = $"{processId}|{protocol}|{destination}";
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            if (!_flows.TryGetValue(flowKey, out var flow))
            {
                flow = new RuntimeFlowState
                {
                    FlowKey = flowKey,
                    ProcessName = processName,
                    Protocol = ResolveProtocolDisplay(protocol, remotePort),
                    RawDestination = destination,
                    DestinationDisplay = destination,
                    Outbound = InferDefaultOutbound(remoteAddress)
                };
                _flows[flowKey] = flow;
            }

            if (isUpload)
            {
                flow.UploadBytes += bytes;
            }
            else
            {
                flow.DownloadBytes += bytes;
            }

            flow.LastSeenUtc = now;
            flow.ProcessName = processName;

            if (_metadataByDestination.TryGetValue(destination, out var metadata))
            {
                ApplyMetadataLocked(flow, metadata);
            }

            _dirty = true;
        }
    }

    private static bool ShouldTrackRemoteAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal)
            {
                return false;
            }

            return true;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] switch
        {
            0 => false,
            10 => false,
            127 => false,
            169 when bytes[1] == 254 => false,
            172 when bytes[1] is >= 16 and <= 31 => false,
            192 when bytes[1] == 168 => false,
            _ => true
        };
    }

    private static string NormalizeDestination(IPAddress address, int port)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return port > 0 ? $"[{address}]:{port}" : address.ToString();
        }

        return port > 0 ? $"{address}:{port}" : address.ToString();
    }

    private static string ResolveProtocolDisplay(string protocol, int remotePort)
    {
        if (string.Equals(protocol, "tcp", StringComparison.OrdinalIgnoreCase) && remotePort == 443)
        {
            return "tcp (tls)";
        }

        return protocol;
    }

    private static string InferDefaultOutbound(IPAddress remoteAddress)
    {
        return ShouldTrackRemoteAddress(remoteAddress) ? "proxy" : "direct";
    }

    private string ResolveProcessName(int processId)
    {
        lock (_sync)
        {
            if (_processNameCache.TryGetValue(processId, out var cached))
            {
                return cached;
            }
        }

        string resolvedName;
        try
        {
            using var process = Process.GetProcessById(processId);
            resolvedName = process.ProcessName;
        }
        catch
        {
            resolvedName = $"pid:{processId}";
        }

        if (!resolvedName.Contains('.', StringComparison.Ordinal))
        {
            resolvedName += ".exe";
        }

        lock (_sync)
        {
            _processNameCache[processId] = resolvedName;
        }

        return resolvedName;
    }

    private static bool ShouldIgnoreProcess(string processName)
    {
        return processName.Equals("xray.exe", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("VpnClient.App.exe", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("VpnClient.App", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("System", StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyMetadataToExistingFlowLocked(string destination, FlowMetadata metadata)
    {
        foreach (var flow in _flows.Values.Where(flow => string.Equals(flow.RawDestination, destination, StringComparison.OrdinalIgnoreCase)))
        {
            ApplyMetadataLocked(flow, metadata);
        }
    }

    private static void ApplyMetadataLocked(RuntimeFlowState flow, FlowMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(metadata.Outbound))
        {
            flow.Outbound = metadata.Outbound;
        }

        if (!string.IsNullOrWhiteSpace(metadata.DomainAlias)
            && !flow.RawDestination.Contains(metadata.DomainAlias, StringComparison.OrdinalIgnoreCase))
        {
            flow.DestinationDisplay = $"{flow.RawDestination} ({metadata.DomainAlias})";
        }
        else
        {
            flow.DestinationDisplay = flow.RawDestination;
        }
    }

    private static void PruneExpiredFlowsLocked(DateTimeOffset now, IDictionary<string, RuntimeFlowState> flows)
    {
        var expiredKeys = flows
            .Where(pair => now - pair.Value.LastSeenUtc > FlowTtl)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var expiredKey in expiredKeys)
        {
            flows.Remove(expiredKey);
        }
    }

    private void PruneExpiredFlowsLocked(DateTimeOffset now)
    {
        PruneExpiredFlowsLocked(now, _flows);
    }

    private static string? TryExtractConnectionId(string xrayLine)
    {
        var match = ConnectionIdRegex.Match(xrayLine);
        return match.Success ? match.Groups["id"].Value : null;
    }

    private static string? TryExtractDestination(string xrayLine)
    {
        foreach (var regex in new[]
                 {
                     ConnectHostRegex,
                     SniffedDomainRegex,
                     AcceptedRegex,
                     TunnelingRegex,
                     OutboundConnectionRegex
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

            return NormalizeXrayDestination(raw);
        }

        return null;
    }

    private static string? TryExtractSniffedDomain(string xrayLine)
    {
        var match = SniffedDomainRegex.Match(xrayLine);
        if (!match.Success)
        {
            return null;
        }

        var domain = match.Groups["dest"].Value.Trim();
        return string.IsNullOrWhiteSpace(domain) ? null : domain;
    }

    private static string? TryExtractOutbound(string xrayLine)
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

        return null;
    }

    private static string NormalizeXrayDestination(string destination)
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

    private void EmitDiagnostic(string message)
    {
        DiagnosticLogReceived?.Invoke(message);
    }

    private sealed class RuntimeFlowState
    {
        public string FlowKey { get; set; } = string.Empty;

        public string RawDestination { get; set; } = "-";

        public string DestinationDisplay { get; set; } = "-";

        public string ProcessName { get; set; } = "-";

        public string Protocol { get; set; } = "-";

        public string Outbound { get; set; } = "-";

        public long UploadBytes { get; set; }

        public long DownloadBytes { get; set; }

        public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.MinValue;
    }

    private sealed class FlowMetadata
    {
        public string? Destination { get; set; }

        public string? DomainAlias { get; set; }

        public string? Outbound { get; set; }

        public FlowMetadata Clone()
        {
            return new FlowMetadata
            {
                Destination = Destination,
                DomainAlias = DomainAlias,
                Outbound = Outbound
            };
        }
    }
}

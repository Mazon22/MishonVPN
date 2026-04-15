namespace VpnClient.Core.Models;

public sealed record ConnectionProbeResult(
    bool RemoteEndpointReachable,
    bool SocksInboundReady,
    bool HttpInboundReady,
    bool LocalDnsResolved,
    bool OutboundIpReachable,
    bool InternetReachable,
    bool SkippedOutboundHttpProbes,
    string? FailureReason,
    IReadOnlyList<string> LogLines)
{
    public bool ProxyReady => HttpInboundReady;

    public bool IsWarmupReady => RemoteEndpointReachable && HttpInboundReady;

    public bool IsSuccess => SkippedOutboundHttpProbes
        ? IsWarmupReady
        : HttpInboundReady && OutboundIpReachable && InternetReachable;
}

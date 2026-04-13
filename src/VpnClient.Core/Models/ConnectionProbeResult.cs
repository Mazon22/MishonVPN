namespace VpnClient.Core.Models;

public sealed record ConnectionProbeResult(
    bool RemoteEndpointReachable,
    bool SocksInboundReady,
    bool HttpInboundReady,
    bool LocalDnsResolved,
    bool OutboundIpReachable,
    bool InternetReachable,
    string? FailureReason,
    IReadOnlyList<string> LogLines)
{
    public bool ProxyReady => HttpInboundReady;

    public bool IsSuccess => HttpInboundReady && OutboundIpReachable && InternetReachable;
}

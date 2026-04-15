namespace VpnClient.Core.Models;

public sealed record RuntimeFlowSnapshot(
    string FlowKey,
    string DestinationDisplay,
    string ProcessName,
    string Protocol,
    string Outbound,
    RuntimeFlowTraffic Traffic,
    DateTimeOffset LastSeenUtc);

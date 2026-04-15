namespace VpnClient.Core.Models;

public sealed record RuntimeFlowMonitorStartResult(
    bool IsSuccess,
    string? FailureReason = null);

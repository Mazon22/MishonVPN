namespace VpnClient.Core.Models;

public sealed record TunCleanupResult(
    bool IsSuccess,
    bool RoutesRemoved,
    bool AdapterReleased,
    bool StaleStateDetected,
    bool RequiresElevationForCompleteCleanup,
    string? FailureReason,
    IReadOnlyList<string> LogLines);

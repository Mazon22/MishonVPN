namespace VpnClient.Core.Models;

public sealed record StartupRecoveryResult(
    IReadOnlyList<string> LogLines,
    bool HasIncompleteTunCleanupWarning,
    string? IncompleteTunCleanupWarning,
    bool RequiresAdministratorForTunCleanup);

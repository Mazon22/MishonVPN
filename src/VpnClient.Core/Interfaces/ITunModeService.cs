using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface ITunModeService
{
    bool IsSupported { get; }

    TunSupportStatus GetSupportStatus(string? toolsDirectory = null);

    Task<TunSetupResult> EnableAsync(
        VpnProfile profile,
        string? toolsDirectory = null,
        CancellationToken cancellationToken = default);

    Task<bool> ProbeInternetAsync(CancellationToken cancellationToken = default);

    Task<TunCleanupResult> CleanupAsync(
        VpnProfile? profile = null,
        CancellationToken cancellationToken = default);
}

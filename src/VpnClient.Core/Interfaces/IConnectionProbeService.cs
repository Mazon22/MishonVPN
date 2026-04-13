using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IConnectionProbeService
{
    Task<ConnectionProbeResult> ProbeAsync(
        VpnProfile profile,
        LocalProxyOptions localProxyOptions,
        CancellationToken cancellationToken = default);
}

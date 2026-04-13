using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IVpnExitInfoService
{
    Task<VpnExitInfo> ResolveAsync(
        LocalProxyOptions localProxyOptions,
        CancellationToken cancellationToken = default);
}

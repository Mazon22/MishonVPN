using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

public sealed class PlaceholderVpnSessionService : IVpnSessionService
{
    public Task ConnectAsync(VpnProfileSummary profile, CancellationToken cancellationToken = default)
    {
        throw new NotImplementedException(
            "VPN session orchestration is intentionally not implemented in this skeleton.");
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        throw new NotImplementedException(
            "VPN disconnect orchestration is intentionally not implemented in this skeleton.");
    }
}

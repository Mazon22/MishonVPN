using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IVpnSessionService
{
    Task ConnectAsync(VpnProfileSummary profile, CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}

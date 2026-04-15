using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IStartupRecoveryService
{
    Task<StartupRecoveryResult> RecoverAsync(CancellationToken cancellationToken = default);
}

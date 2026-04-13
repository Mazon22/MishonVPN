using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IAppSettingsStore
{
    Task<AppSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettingsSnapshot settings, CancellationToken cancellationToken = default);
}

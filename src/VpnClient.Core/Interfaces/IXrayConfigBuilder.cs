using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IXrayConfigBuilder
{
    XrayConfigBuildResult Build(
        VpnProfile profile,
        LocalProxyOptions localProxyOptions,
        VpnConnectionMode connectionMode);

    Task<string> WriteToAppDataAsync(
        XrayConfigBuildResult buildResult,
        CancellationToken cancellationToken = default);
}

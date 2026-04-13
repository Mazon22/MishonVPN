using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IXrayProcessService
{
    XrayProcessState State { get; }

    event Action<XrayProcessState>? StateChanged;

    event Action<string>? LogLineReceived;

    Task StartAsync(
        string configPath,
        string? toolsDirectory = null,
        int[]? portsToFreeze = null,
        CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

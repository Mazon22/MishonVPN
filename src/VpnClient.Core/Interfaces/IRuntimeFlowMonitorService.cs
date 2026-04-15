using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IRuntimeFlowMonitorService
{
    bool IsSupported { get; }

    bool IsRunning { get; }

    event Action? SnapshotUpdated;

    event Action<string>? DiagnosticLogReceived;

    RuntimeFlowMonitorStartResult StartTunSession(TunRuntimeFlowOptions options);

    void ProcessXrayRuntimeLogLine(string message);

    IReadOnlyList<RuntimeFlowSnapshot> GetSnapshots();

    void Stop();

    void Reset();
}

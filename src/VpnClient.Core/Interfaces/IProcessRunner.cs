using VpnClient.Core.Models;

namespace VpnClient.Core.Interfaces;

public interface IProcessRunner
{
    Task<ProcessExecutionResult> RunAsync(
        ProcessExecutionRequest request,
        CancellationToken cancellationToken = default);
}

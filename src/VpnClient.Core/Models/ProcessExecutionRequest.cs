namespace VpnClient.Core.Models;

public sealed record ProcessExecutionRequest(
    string FileName,
    string Arguments,
    string? WorkingDirectory = null);

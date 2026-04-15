namespace VpnClient.Core.Models;

public sealed record TunSetupResult(
    bool IsSuccess,
    string AdapterName,
    int? AdapterInterfaceIndex,
    string? RemoteServerIp,
    string? FailureReason,
    IReadOnlyList<string> LogLines);

namespace VpnClient.Core.Models;

public sealed record TunSupportStatus(
    bool IsSupported,
    bool IsElevated,
    bool WintunPresent,
    string AdapterName,
    string ExpectedWintunDllPath,
    string? FailureReason = null)
{
    public bool IsReady => IsSupported && IsElevated && WintunPresent && string.IsNullOrWhiteSpace(FailureReason);
}

namespace VpnClient.Core.Models;

public sealed record VpnProfileSummary(
    string DisplayName,
    string Endpoint,
    string Transport,
    string SourceDisplayName)
{
    public static VpnProfileSummary Placeholder { get; } = new(
        DisplayName: "No profile selected",
        Endpoint: "Profile import is not implemented in this skeleton.",
        Transport: "Protocol handling is intentionally deferred.",
        SourceDisplayName: "Placeholder");
}

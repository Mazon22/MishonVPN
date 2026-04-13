namespace VpnClient.Core.Models;

public sealed record VpnExitInfo(
    string IpAddress,
    string CountryCode,
    string CountryName,
    string FlagEmoji,
    string? FailureReason = null)
{
    public static VpnExitInfo Unknown(string? failureReason = null) => new(
        IpAddress: "Unknown",
        CountryCode: string.Empty,
        CountryName: "Unknown",
        FlagEmoji: "--",
        FailureReason: failureReason);

    public bool HasExitIp => !string.Equals(IpAddress, "Unknown", StringComparison.OrdinalIgnoreCase);

    public bool HasCountry => !string.Equals(CountryName, "Unknown", StringComparison.OrdinalIgnoreCase);

    public bool HasFlag => !string.Equals(FlagEmoji, "--", StringComparison.Ordinal);
}

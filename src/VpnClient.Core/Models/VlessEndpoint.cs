using System.Globalization;

namespace VpnClient.Core.Models;

public sealed record VlessEndpoint(
    Guid UserId,
    string Host,
    int Port,
    string? Encryption,
    string? Security,
    string? Network,
    string? ServerNameIndication,
    string? Flow,
    RealityOptions RealityOptions)
{
    public static VlessEndpoint Placeholder { get; } = new(
        UserId: Guid.Empty,
        Host: "(not parsed)",
        Port: 0,
        Encryption: null,
        Security: null,
        Network: null,
        ServerNameIndication: null,
        Flow: null,
        RealityOptions: RealityOptions.None);

    public string HostPort =>
        Port > 0
            ? $"{FormatHostForDisplay(Host)}:{Port.ToString(CultureInfo.InvariantCulture)}"
            : Host;

    public string UserIdDisplay =>
        UserId == Guid.Empty
            ? "(not parsed)"
            : UserId.ToString("D");

    public string MaskedUserIdDisplay =>
        UserId == Guid.Empty
            ? "(not parsed)"
            : MaskValue(UserId.ToString("D"), prefixLength: 8, suffixLength: 4);

    public string PortDisplay =>
        Port > 0
            ? Port.ToString(CultureInfo.InvariantCulture)
            : "(not parsed)";

    public string EncryptionDisplay => DisplayOrPlaceholder(Encryption);

    public string SecurityDisplay => DisplayOrPlaceholder(Security);

    public string NetworkDisplay => DisplayOrPlaceholder(Network);

    public string ServerNameIndicationDisplay => DisplayOrPlaceholder(ServerNameIndication);

    public string FlowDisplay => DisplayOrPlaceholder(Flow);

    private static string DisplayOrPlaceholder(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? "(not specified)"
            : value;

    private static string FormatHostForDisplay(string host) =>
        host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal)
            ? $"[{host}]"
            : host;

    private static string MaskValue(string value, int prefixLength, int suffixLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "(not specified)";
        }

        if (value.Length <= prefixLength + suffixLength)
        {
            return new string('*', value.Length);
        }

        return $"{value[..prefixLength]}...{value[^suffixLength..]}";
    }
}

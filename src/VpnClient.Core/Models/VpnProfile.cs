namespace VpnClient.Core.Models;

public sealed record VpnProfile(
    string? Name,
    string SourceUri,
    VlessEndpoint Endpoint)
{
    public static VpnProfile Placeholder { get; } = new(
        Name: null,
        SourceUri: string.Empty,
        Endpoint: VlessEndpoint.Placeholder);

    /// <summary>
    /// Sample VLESS profile loaded on first launch when no profile exists.
    /// Uses REALITY + TCP + xtls-rprx-vision flow.
    /// </summary>
    public const string SampleVlessUri =
        "vless://310dec8f-4ac7-4457-9ef8-cdfae0b92ecb@2.26.113.39:20988"
        + "?encryption=none&security=reality&pqv=&type=tcp"
        + "&sni=www.cisco.com&fp=chrome"
        + "&pbk=q6CRfHcE1XzuMRr2rowX1Y3-izNRCA_pzObNh_6N9iE"
        + "&sid=6ba85179e30d4fc2&flow=xtls-rprx-vision"
        + "#310dec8f-vless_reality_vision";

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Name)
            ? Endpoint.HostPort
            : Name;

    public string ProfileLabelDisplay =>
        string.IsNullOrWhiteSpace(Name)
            ? "(not provided)"
            : Name;
}
 
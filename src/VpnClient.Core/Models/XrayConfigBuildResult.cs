namespace VpnClient.Core.Models;

public sealed record XrayConfigBuildResult(
    string Json,
    string PreviewJson,
    string Summary,
    LocalProxyOptions LocalProxyOptions,
    VpnConnectionMode ConnectionMode);

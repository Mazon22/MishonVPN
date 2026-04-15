namespace VpnClient.Core.Models;

public sealed record SystemProxyState(
    bool IsEnabled,
    string? ProxyServer)
{
    public bool MatchesEndpoint(string endpoint)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(ProxyServer) || string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        return ProxyServer.Contains(endpoint, StringComparison.OrdinalIgnoreCase);
    }
}

namespace VpnClient.Core.Models;

public sealed record LocalProxyOptions(
    string ListenAddress,
    int SocksPort,
    int HttpPort)
{
    public string ClientAccessAddress => NormalizeClientAccessAddress(ListenAddress);

    public string SocksProxyEndpoint => $"{ClientAccessAddress}:{SocksPort}";

    public string HttpProxyEndpoint => $"{ClientAccessAddress}:{HttpPort}";

    public static LocalProxyOptions Default { get; } = new(
        ListenAddress: "127.0.0.1",
        SocksPort: 10808,
        HttpPort: 10809);

    private static string NormalizeClientAccessAddress(string listenAddress)
    {
        if (string.IsNullOrWhiteSpace(listenAddress))
        {
            return "127.0.0.1";
        }

        return listenAddress switch
        {
            "0.0.0.0" => "127.0.0.1",
            "::" => "127.0.0.1",
            "[::]" => "127.0.0.1",
            "*" => "127.0.0.1",
            _ => listenAddress
        };
    }
}

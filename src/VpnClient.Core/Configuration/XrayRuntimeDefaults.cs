namespace VpnClient.Core.Configuration;

public static class XrayRuntimeDefaults
{
    public const string SocksInboundTag = "socks-in";
    public const string HttpInboundTag = "http-in";
    public const string ProxyOutboundTag = "proxy";

    public const string MetricsTag = "metrics";
    public const string MetricsListenAddress = "127.0.0.1";
    public const int MetricsPort = 18789;

    public static string MetricsListenEndpoint => $"{MetricsListenAddress}:{MetricsPort}";

    public static string MetricsVarsUrl => $"http://{MetricsListenEndpoint}/debug/vars";
}

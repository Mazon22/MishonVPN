namespace VpnClient.Core.Configuration;

public static class XrayRuntimeDefaults
{
    public const string SocksInboundTag = "socks-in";
    public const string HttpInboundTag = "http-in";
    public const string TunInboundTag = "tun-in";
    public const string ProxyOutboundTag = "proxy";

    public const string MetricsTag = "metrics";
    public const string MetricsListenAddress = "127.0.0.1";
    public const int MetricsPort = 18789;
    public const string TunAdapterName = "MishonVPN TUN";
    public const int TunMtu = 1500;
    public const string WintunDllName = "wintun.dll";
    public const string TunPrimaryDnsServer = "1.1.1.1";
    public const string TunSecondaryDnsServer = "1.0.0.1";

    public static string MetricsListenEndpoint => $"{MetricsListenAddress}:{MetricsPort}";

    public static string MetricsVarsUrl => $"http://{MetricsListenEndpoint}/debug/vars";
}

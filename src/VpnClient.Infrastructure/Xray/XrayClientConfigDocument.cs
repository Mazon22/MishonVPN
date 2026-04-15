namespace VpnClient.Infrastructure.Xray;

internal sealed record XrayClientConfigDocument(
    XrayLog Log,
    IReadOnlyList<XrayInbound> Inbounds,
    IReadOnlyList<XrayOutbound> Outbounds,
    XrayRouting Routing,
    XrayDns? Dns = null,
    XrayMetrics? Metrics = null,
    XrayStats? Stats = null,
    XrayPolicy? Policy = null);

internal sealed record XrayLog(
    string Loglevel);

internal sealed record XrayMetrics(
    string Tag,
    string Listen);

internal sealed record XrayStats;

internal sealed record XrayPolicy(
    XraySystemPolicy? System = null,
    IReadOnlyDictionary<string, XrayLevelPolicy>? Levels = null);

internal sealed record XraySystemPolicy(
    bool StatsInboundUplink,
    bool StatsInboundDownlink,
    bool StatsOutboundUplink,
    bool StatsOutboundDownlink);

internal sealed record XrayLevelPolicy(
    bool? StatsUserUplink = null,
    bool? StatsUserDownlink = null);

internal sealed record XrayInbound(
    string Tag,
    string Protocol,
    object Settings,
    string? Listen = null,
    int? Port = null,
    XraySniffing? Sniffing = null);

internal sealed record XrayTunInboundSettings(
    string Name,
    int Mtu,
    int UserLevel = 0);

internal sealed record XraySniffing(
    bool Enabled,
    IReadOnlyList<string> DestOverride);

internal sealed record XraySocksInboundSettings(
    string Auth,
    bool Udp);

internal sealed record XrayHttpInboundSettings(
    bool AllowTransparent);

internal sealed record XrayOutbound(
    string Tag,
    string Protocol,
    object Settings,
    XrayStreamSettings? StreamSettings = null);

internal sealed record XrayVlessOutboundSettings(
    IReadOnlyList<XrayVnextServer> Vnext);

internal sealed record XrayVnextServer(
    string Address,
    int Port,
    IReadOnlyList<XrayVlessUser> Users);

internal sealed record XrayVlessUser(
    string Id,
    string Encryption,
    string? Flow = null);

internal sealed record XrayEmptySettings;

internal sealed record XrayStreamSettings(
    string Network,
    string Security,
    XrayRealitySettings RealitySettings,
    XrayTcpSettings? TcpSettings = null);

internal sealed record XrayRealitySettings(
    bool Show,
    string ServerName,
    string Fingerprint,
    string PublicKey,
    string? ShortId = null,
    string? SpiderX = null);

internal sealed record XrayTcpSettings(
    XrayHeader Header);

internal sealed record XrayHeader(
    string Type);

internal sealed record XrayRouting(
    string DomainStrategy,
    IReadOnlyList<XrayRoutingRule> Rules);

internal sealed record XrayRoutingRule(
    string Type,
    string OutboundTag,
    IReadOnlyList<string>? Ip = null,
    IReadOnlyList<string>? Domain = null,
    IReadOnlyList<string>? Protocol = null);

internal sealed record XrayDns(
    IReadOnlyList<string> Servers,
    string? QueryStrategy = null);

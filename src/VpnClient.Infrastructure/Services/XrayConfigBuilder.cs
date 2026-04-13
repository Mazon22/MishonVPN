using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VpnClient.Core.Configuration;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.Xray;

namespace VpnClient.Infrastructure.Services;

public sealed class XrayConfigBuilder : IXrayConfigBuilder
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private readonly string _configFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VpnClient",
        "xray",
        "config.json");

    public XrayConfigBuildResult Build(VpnProfile profile, LocalProxyOptions localProxyOptions)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(localProxyOptions);

        ValidateProfile(profile);
        ValidateLocalProxyOptions(localProxyOptions);

        var effectiveEncryption = ResolveEncryption(profile.Endpoint.Encryption);
        var effectiveNetwork = ResolveNetwork(profile.Endpoint.Network);

        var rawDocument = CreateDocument(
            profile,
            localProxyOptions,
            effectiveEncryption,
            effectiveNetwork,
            maskSensitiveValues: false);

        var previewDocument = CreateDocument(
            profile,
            localProxyOptions,
            effectiveEncryption,
            effectiveNetwork,
            maskSensitiveValues: true);

        return new XrayConfigBuildResult(
            Json: JsonSerializer.Serialize(rawDocument, SerializerOptions),
            PreviewJson: JsonSerializer.Serialize(previewDocument, SerializerOptions),
            Summary: BuildSummary(profile, localProxyOptions),
            LocalProxyOptions: localProxyOptions);
    }

    public async Task<string> WriteToAppDataAsync(
        XrayConfigBuildResult buildResult,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buildResult);

        var directoryPath = Path.GetDirectoryName(_configFilePath)
            ?? throw new InvalidOperationException("The Xray config directory could not be resolved.");

        Directory.CreateDirectory(directoryPath);

        // Use UTF-8 without BOM — newer xray versions reject files with a BOM.
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        await File.WriteAllTextAsync(
            _configFilePath,
            buildResult.Json,
            utf8NoBom,
            cancellationToken);

        return _configFilePath;
    }

    private static XrayClientConfigDocument CreateDocument(
        VpnProfile profile,
        LocalProxyOptions localProxyOptions,
        string encryption,
        string network,
        bool maskSensitiveValues)
    {
        var endpoint = profile.Endpoint;
        var userId = maskSensitiveValues
            ? MaskValue(endpoint.UserId.ToString("D"), prefixLength: 8, suffixLength: 4)
            : endpoint.UserId.ToString("D");
        var realityPublicKey = maskSensitiveValues
            ? MaskValue(endpoint.RealityOptions.PublicKey, prefixLength: 6, suffixLength: 4)
            : endpoint.RealityOptions.PublicKey!;
        var shortId = maskSensitiveValues
            ? MaskValue(endpoint.RealityOptions.ShortId, prefixLength: 2, suffixLength: 2)
            : endpoint.RealityOptions.ShortId;
        var flow = string.IsNullOrWhiteSpace(endpoint.Flow)
            ? null
            : endpoint.Flow;
        var spiderX = endpoint.RealityOptions.SpiderX;
        
        // Reality servers require spiderX to simulate browser behavior during handshake.
        // Default to "/" if not specified in the profile.
        if (string.IsNullOrWhiteSpace(spiderX))
        {
            spiderX = "/";
        }

        var proxyOutbound = new XrayOutbound(
            Tag: "proxy",
            Protocol: "vless",
            Settings: new XrayVlessOutboundSettings(
                Vnext:
                [
                    new XrayVnextServer(
                        Address: endpoint.Host,
                        Port: endpoint.Port,
                        Users:
                        [
                            new XrayVlessUser(
                                Id: userId,
                                Encryption: encryption,
                                Flow: flow)
                        ])
                ]),
            StreamSettings: new XrayStreamSettings(
                Network: network,
                Security: "reality",
                RealitySettings: new XrayRealitySettings(
                    Show: false,
                    ServerName: endpoint.ServerNameIndication!,
                    Fingerprint: endpoint.RealityOptions.Fingerprint!,
                    PublicKey: realityPublicKey,
                    ShortId: string.IsNullOrWhiteSpace(shortId) ? null : shortId,
                    SpiderX: spiderX)));

        return new XrayClientConfigDocument(
            Log: new XrayLog(Loglevel: "info"),
            Inbounds:
            [
                new XrayInbound(
                    Tag: "socks-in",
                    Listen: localProxyOptions.ListenAddress,
                    Port: localProxyOptions.SocksPort,
                    Protocol: "socks",
                    Settings: new XraySocksInboundSettings(
                        Auth: "noauth",
                        Udp: true),
                    Sniffing: CreateSniffing()),
                new XrayInbound(
                    Tag: "http-in",
                    Listen: localProxyOptions.ListenAddress,
                    Port: localProxyOptions.HttpPort,
                    Protocol: "http",
                    Settings: new XrayHttpInboundSettings(
                        AllowTransparent: false),
                    Sniffing: CreateSniffing())
            ],
            Outbounds:
            [
                proxyOutbound,
                new XrayOutbound(
                    Tag: "direct",
                    Protocol: "freedom",
                    Settings: new XrayEmptySettings()),
                new XrayOutbound(
                    Tag: "block",
                    Protocol: "blackhole",
                    Settings: new XrayEmptySettings())
            ],
            Routing: new XrayRouting(
                DomainStrategy: "AsIs",
                Rules:
                [
                    new XrayRoutingRule(
                        Type: "field",
                        OutboundTag: "direct",
                        Domain:
                        [
                            "domain:localhost"
                        ]),
                    new XrayRoutingRule(
                        Type: "field",
                        OutboundTag: "direct",
                        Ip:
                        [
                            "0.0.0.0/8",
                            "10.0.0.0/8",
                            "100.64.0.0/10",
                            "127.0.0.0/8",
                            "169.254.0.0/16",
                            "172.16.0.0/12",
                            "192.0.0.0/24",
                            "192.0.2.0/24",
                            "192.168.0.0/16",
                            "198.18.0.0/15",
                            "198.51.100.0/24",
                            "203.0.113.0/24",
                            "::1/128",
                            "fc00::/7",
                            "fe80::/10"
                        ]),
                    new XrayRoutingRule(
                        Type: "field",
                        OutboundTag: "block",
                        Protocol:
                        [
                            "bittorrent"
                        ])
                ]),
            Metrics: new XrayMetrics(
                Tag: XrayRuntimeDefaults.MetricsTag,
                Listen: XrayRuntimeDefaults.MetricsListenEndpoint),
            Stats: new XrayStats(),
            Policy: new XrayPolicy(
                System: new XraySystemPolicy(
                    StatsInboundUplink: true,
                    StatsInboundDownlink: true,
                    StatsOutboundUplink: true,
                    StatsOutboundDownlink: true)));
    }

    private static XraySniffing CreateSniffing()
    {
        return new XraySniffing(
            Enabled: true,
            DestOverride:
            [
                "http",
                "tls",
                "quic"
            ]);
    }

    private static string BuildSummary(VpnProfile profile, LocalProxyOptions localProxyOptions)
    {
        var endpoint = profile.Endpoint;
        var lines = new List<string>
        {
            "Xray config preview is ready for VLESS + REALITY + TCP.",
            $"Remote endpoint: {endpoint.HostPort}",
            $"Profile label: {profile.ProfileLabelDisplay}",
            $"UUID: {MaskValue(endpoint.UserId.ToString("D"), prefixLength: 8, suffixLength: 4)}",
            $"Flow: {endpoint.FlowDisplay}",
            $"SNI: {endpoint.ServerNameIndicationDisplay}",
            $"Public key: {MaskValue(endpoint.RealityOptions.PublicKey, prefixLength: 6, suffixLength: 4)}",
            $"SpiderX: {endpoint.RealityOptions.SpiderXDisplay}",
            $"Local SOCKS5: {localProxyOptions.ListenAddress}:{localProxyOptions.SocksPort}",
            $"Local HTTP: {localProxyOptions.ListenAddress}:{localProxyOptions.HttpPort}",
            $"Xray metrics: {XrayRuntimeDefaults.MetricsListenEndpoint}/debug/vars",
            "The preview masks sensitive values. Copying or writing uses the full config."
        };

        return string.Join(Environment.NewLine, lines);
    }

    private static void ValidateProfile(VpnProfile profile)
    {
        if (profile.Endpoint.UserId == Guid.Empty)
        {
            throw new XrayConfigBuildException(
                "The current profile does not contain a valid VLESS UUID.");
        }

        if (string.IsNullOrWhiteSpace(profile.Endpoint.Host))
        {
            throw new XrayConfigBuildException(
                "The current profile does not contain a remote host.");
        }

        if (profile.Endpoint.Port is <= 0 or > 65535)
        {
            throw new XrayConfigBuildException(
                "The current profile does not contain a valid remote port.");
        }

        if (!string.Equals(profile.Endpoint.Security, "reality", StringComparison.OrdinalIgnoreCase))
        {
            throw new XrayConfigBuildException(
                "This step only supports profiles with security=reality.");
        }

        if (string.IsNullOrWhiteSpace(profile.Endpoint.ServerNameIndication))
        {
            throw new XrayConfigBuildException(
                "The current profile is missing the SNI value required for REALITY.");
        }

        if (string.IsNullOrWhiteSpace(profile.Endpoint.RealityOptions.Fingerprint))
        {
            throw new XrayConfigBuildException(
                "The current profile is missing the REALITY fingerprint ('fp').");
        }

        if (string.IsNullOrWhiteSpace(profile.Endpoint.RealityOptions.PublicKey))
        {
            throw new XrayConfigBuildException(
                "The current profile is missing the REALITY public key ('pbk').");
        }
    }

    private static void ValidateLocalProxyOptions(LocalProxyOptions localProxyOptions)
    {
        if (string.IsNullOrWhiteSpace(localProxyOptions.ListenAddress))
        {
            throw new XrayConfigBuildException(
                "The local proxy listen address must not be empty.");
        }

        if (localProxyOptions.SocksPort is <= 0 or > 65535)
        {
            throw new XrayConfigBuildException(
                "The SOCKS5 port must be between 1 and 65535.");
        }

        if (localProxyOptions.HttpPort is <= 0 or > 65535)
        {
            throw new XrayConfigBuildException(
                "The HTTP port must be between 1 and 65535.");
        }

        if (localProxyOptions.SocksPort == localProxyOptions.HttpPort)
        {
            throw new XrayConfigBuildException(
                "The SOCKS5 and HTTP local proxy ports must be different.");
        }
    }

    private static string ResolveEncryption(string? encryption)
    {
        if (string.IsNullOrWhiteSpace(encryption))
        {
            return "none";
        }

        if (!string.Equals(encryption, "none", StringComparison.OrdinalIgnoreCase))
        {
            throw new XrayConfigBuildException(
                "This step only supports VLESS profiles with encryption=none.");
        }

        return encryption;
    }

    private static string ResolveNetwork(string? network)
    {
        if (string.IsNullOrWhiteSpace(network))
        {
            return "tcp";
        }

        if (!string.Equals(network, "tcp", StringComparison.OrdinalIgnoreCase))
        {
            throw new XrayConfigBuildException(
                "This step only supports VLESS profiles that use TCP transport.");
        }

        return network;
    }

    private static string MaskValue(string? value, int prefixLength, int suffixLength)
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

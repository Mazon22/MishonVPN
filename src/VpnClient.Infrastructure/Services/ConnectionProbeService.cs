using System.Net;
using System.Net.Sockets;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

public sealed class ConnectionProbeService : IConnectionProbeService
{
    private static readonly Uri OutboundProbeUri = new("https://1.1.1.1/cdn-cgi/trace");
    private static readonly Uri InternetProbeUri = new("https://www.cloudflare.com/cdn-cgi/trace");
    private const string DnsProbeHost = "www.cloudflare.com";

    public async Task<ConnectionProbeResult> ProbeAsync(
        VpnProfile profile,
        LocalProxyOptions localProxyOptions,
        bool includeOutboundHttpProbes = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(localProxyOptions);

        var logLines = new List<string>
        {
            $"[probe] Verifying local proxies on {localProxyOptions.ClientAccessAddress} " +
            $"(SOCKS5 {localProxyOptions.SocksPort}, HTTP {localProxyOptions.HttpPort})..."
        };

        var remoteEndpointReachable = await TryReachRemoteEndpointAsync(
            profile.Endpoint.Host,
            profile.Endpoint.Port,
            logLines,
            cancellationToken);

        var socksInboundReady = await WaitForTcpEndpointAsync(
            localProxyOptions.ClientAccessAddress,
            localProxyOptions.SocksPort,
            "SOCKS5",
            isRequired: false,
            logLines,
            cancellationToken);

        var httpInboundReady = await WaitForTcpEndpointAsync(
            localProxyOptions.ClientAccessAddress,
            localProxyOptions.HttpPort,
            "HTTP",
            isRequired: true,
            logLines,
            cancellationToken);

        var localDnsResolved = await TryResolveDnsAsync(logLines, cancellationToken);

        bool outboundIpReachable = false;
        bool internetReachable = false;

        if (!includeOutboundHttpProbes)
        {
            logLines.Add("[probe] Fast warm-up path selected. Skipping outbound HTTP connectivity probes before TUN route activation.");
        }
        else if (httpInboundReady)
        {
            outboundIpReachable = await TryHttpProbeAsync(
                localProxyOptions.HttpProxyEndpoint,
                OutboundProbeUri,
                "Outbound connectivity",
                logLines,
                cancellationToken);

            if (outboundIpReachable)
            {
                internetReachable = await TryHttpProbeAsync(
                    localProxyOptions.HttpProxyEndpoint,
                    InternetProbeUri,
                    "Internet reachability and domain access",
                    logLines,
                    cancellationToken);
            }
        }
        else
        {
            logLines.Add("[probe] Skipping outbound HTTP probes because the local HTTP inbound never became ready.");
        }

        return new ConnectionProbeResult(
            RemoteEndpointReachable: remoteEndpointReachable,
            SocksInboundReady: socksInboundReady,
            HttpInboundReady: httpInboundReady,
            LocalDnsResolved: localDnsResolved,
            OutboundIpReachable: outboundIpReachable,
            InternetReachable: internetReachable,
            SkippedOutboundHttpProbes: !includeOutboundHttpProbes,
            FailureReason: BuildFailureReason(
                remoteEndpointReachable,
                httpInboundReady,
                outboundIpReachable,
                internetReachable,
                localDnsResolved,
                skippedOutboundHttpProbes: !includeOutboundHttpProbes),
            LogLines: logLines);
    }

    private static async Task<bool> TryReachRemoteEndpointAsync(
        string host,
        int port,
        ICollection<string> logLines,
        CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            await client.ConnectAsync(host, port, timeoutCts.Token);
            logLines.Add($"[probe] Remote endpoint {host}:{port} accepted a direct TCP connection.");
            return true;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logLines.Add($"[probe] WARNING: Direct TCP check to remote endpoint {host}:{port} timed out: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            logLines.Add($"[probe] WARNING: Direct TCP check to remote endpoint {host}:{port} failed: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> WaitForTcpEndpointAsync(
        string host,
        int port,
        string protocolLabel,
        bool isRequired,
        ICollection<string> logLines,
        CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(6);
        Exception? lastException = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(750));

            try
            {
                await client.ConnectAsync(host, port, timeoutCts.Token);
                logLines.Add($"[probe] Local {protocolLabel} inbound accepted a TCP connection on {host}:{port}.");
                return true;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = ex;
            }
            catch (SocketException ex)
            {
                lastException = ex;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }

            await Task.Delay(250, cancellationToken);
        }

        var prefix = isRequired ? "[probe] ERROR" : "[probe] WARNING";
        logLines.Add(
            $"{prefix}: Local {protocolLabel} inbound did not start listening on {host}:{port} within 6s. " +
            $"Last error: {lastException?.Message ?? "unknown"}");

        return false;
    }

    private static async Task<bool> TryResolveDnsAsync(
        ICollection<string> logLines,
        CancellationToken cancellationToken)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(DnsProbeHost, cancellationToken);

            if (addresses.Length == 0)
            {
                logLines.Add($"[probe] WARNING: Local DNS returned no addresses for {DnsProbeHost}.");
                return false;
            }

            var preview = string.Join(", ", addresses.Take(2).Select(address => address.ToString()));
            logLines.Add($"[probe] Local DNS resolved {DnsProbeHost} to {preview}.");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logLines.Add($"[probe] WARNING: Local DNS lookup for {DnsProbeHost} failed: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> TryHttpProbeAsync(
        string proxyEndpoint,
        Uri requestUri,
        string purpose,
        ICollection<string> logLines,
        CancellationToken cancellationToken)
    {
        Exception? lastException = null;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var handler = new SocketsHttpHandler
                {
                    Proxy = new WebProxy($"http://{proxyEndpoint}"),
                    UseProxy = true,
                    AllowAutoRedirect = true,
                    ConnectTimeout = TimeSpan.FromSeconds(6),
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                    UseCookies = false
                };

                using var httpClient = new HttpClient(handler)
                {
                    Timeout = TimeSpan.FromSeconds(10)
                };

                using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                request.Headers.UserAgent.ParseAdd("MishonVPN/1.0");

                using var response = await httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    logLines.Add(
                        $"[probe] {purpose} succeeded through {proxyEndpoint} " +
                        $"using {requestUri} (HTTP {(int)response.StatusCode}).");
                    return true;
                }

                lastException = new HttpRequestException(
                    $"Unexpected status code {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastException = ex;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken);
            }
        }

        logLines.Add(
            $"[probe] ERROR: {purpose} failed through {proxyEndpoint} using {requestUri}. " +
            $"Last error: {lastException?.Message ?? "unknown"}");

        return false;
    }

    private static string BuildFailureReason(
        bool remoteEndpointReachable,
        bool httpInboundReady,
        bool outboundIpReachable,
        bool internetReachable,
        bool localDnsResolved,
        bool skippedOutboundHttpProbes)
    {
        if (!remoteEndpointReachable)
        {
            return "The local proxy is ready, but the remote server port is not reachable from this machine. Check the server IP, port, firewall, ISP blocking, or whether the server is online.";
        }

        if (!httpInboundReady)
        {
            return "Xray started, but the local HTTP proxy never became ready. Browser and system proxy traffic cannot flow.";
        }

        if (skippedOutboundHttpProbes)
        {
            return string.Empty;
        }

        if (!outboundIpReachable)
        {
            return "The local HTTP proxy is listening and the remote server port is reachable, but the VLESS/REALITY tunnel never finishes carrying traffic. The most likely causes are invalid UUID, flow, SNI, public key, short ID, fingerprint, or a server that silently drops invalid handshakes.";
        }

        if (!internetReachable)
        {
            return localDnsResolved
                ? "The tunnel can reach an IP address, but domain-based traffic still fails through the proxy. DNS or routing around domain traffic is the most likely cause."
                : "The tunnel can reach an IP address, but domain-based traffic still fails and local DNS lookup is also failing. DNS resolution is the most likely cause.";
        }

        return string.Empty;
    }
}

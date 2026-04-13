using System.Globalization;
using System.Net;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

public sealed class VpnExitInfoService : IVpnExitInfoService
{
    private static readonly Uri TraceUri = new("https://1.1.1.1/cdn-cgi/trace");

    public async Task<VpnExitInfo> ResolveAsync(
        LocalProxyOptions localProxyOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localProxyOptions);

        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = new WebProxy($"http://{localProxyOptions.HttpProxyEndpoint}"),
                UseProxy = true,
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(5),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false
            };

            using var httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(8)
            };

            using var request = new HttpRequestMessage(HttpMethod.Get, TraceUri);
            request.Headers.UserAgent.ParseAdd("MishonVPN/1.0");

            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);

            response.EnsureSuccessStatusCode();

            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            var values = ParseTraceResponse(responseText);

            if (!values.TryGetValue("ip", out var ipAddress) || string.IsNullOrWhiteSpace(ipAddress))
            {
                return VpnExitInfo.Unknown("Cloudflare trace did not return an exit IP.");
            }

            var countryCode = values.TryGetValue("loc", out var countryCodeValue)
                ? countryCodeValue.Trim().ToUpperInvariant()
                : string.Empty;
            var countryName = ResolveCountryName(countryCode);
            var flagEmoji = ResolveFlagEmoji(countryCode);

            return new VpnExitInfo(
                IpAddress: ipAddress.Trim(),
                CountryCode: countryCode,
                CountryName: countryName,
                FlagEmoji: flagEmoji);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return VpnExitInfo.Unknown(exception.Message);
        }
    }

    private static Dictionary<string, string> ParseTraceResponse(string responseText)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in responseText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = line.IndexOf('=');
            if (separatorIndex <= 0 || separatorIndex >= line.Length - 1)
            {
                continue;
            }

            var key = line[..separatorIndex].Trim();
            var value = line[(separatorIndex + 1)..].Trim();

            if (!string.IsNullOrWhiteSpace(key))
            {
                values[key] = value;
            }
        }

        return values;
    }

    private static string ResolveCountryName(string countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Length != 2)
        {
            return "Unknown";
        }

        try
        {
            return new RegionInfo(countryCode).EnglishName;
        }
        catch
        {
            return "Unknown";
        }
    }

    private static string ResolveFlagEmoji(string countryCode)
    {
        if (string.IsNullOrWhiteSpace(countryCode)
            || countryCode.Length != 2
            || !countryCode.All(static character => character is >= 'A' and <= 'Z'))
        {
            return "--";
        }

        var first = 0x1F1E6 + (countryCode[0] - 'A');
        var second = 0x1F1E6 + (countryCode[1] - 'A');
        return string.Concat(char.ConvertFromUtf32(first), char.ConvertFromUtf32(second));
    }
}

using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Core.Parsing;

namespace VpnClient.Infrastructure.Services;

public sealed class VlessUriParser : IVpnProfileParser
{
    private const string SupportedScheme = "vless";

    public VpnProfile Parse(string rawProfileContent)
    {
        var result = TryParse(rawProfileContent);

        if (result.IsSuccess && result.Profile is not null)
        {
            return result.Profile;
        }

        throw new VpnProfileParseException(
            result.ErrorMessage ?? "The VLESS URI could not be parsed.");
    }

    public VpnProfileParseResult TryParse(string rawProfileContent)
    {
        if (string.IsNullOrWhiteSpace(rawProfileContent))
        {
            return VpnProfileParseResult.Failure(
                "Enter a VLESS URI before trying to parse it.");
        }

        var candidate = rawProfileContent.Trim();

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return VpnProfileParseResult.Failure(
                "The VLESS URI is not a valid absolute URI.");
        }

        if (!string.Equals(uri.Scheme, SupportedScheme, StringComparison.OrdinalIgnoreCase))
        {
            return VpnProfileParseResult.Failure(
                "Only the 'vless' URI scheme is supported by this parser.");
        }

        if (string.IsNullOrWhiteSpace(uri.UserInfo))
        {
            return VpnProfileParseResult.Failure(
                "The VLESS URI is missing the UUID before '@'.");
        }

        if (!Guid.TryParse(uri.UserInfo, out var userId))
        {
            return VpnProfileParseResult.Failure(
                "The VLESS URI contains an invalid UUID.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return VpnProfileParseResult.Failure(
                "The VLESS URI is missing the host name.");
        }

        if (uri.Port is <= 0 or > 65535)
        {
            return VpnProfileParseResult.Failure(
                "The VLESS URI must include a valid port between 1 and 65535.");
        }

        try
        {
            var queryParameters = ParseQueryParameters(uri.Query);

            var encryption = GetOptionalQueryParameter(queryParameters, "encryption");
            var security = GetOptionalQueryParameter(queryParameters, "security");
            var type = GetOptionalQueryParameter(queryParameters, "type");
            var network = GetOptionalQueryParameter(queryParameters, "network");
            var serverNameIndication = GetOptionalQueryParameter(queryParameters, "sni");
            var fingerprint = GetOptionalQueryParameter(queryParameters, "fp");
            var publicKey = GetOptionalQueryParameter(queryParameters, "pbk")
                ?? GetOptionalQueryParameter(queryParameters, "password");
            var shortId = GetOptionalQueryParameter(queryParameters, "sid");
            var spiderX = GetOptionalQueryParameter(queryParameters, "spx");
            var flow = GetOptionalQueryParameter(queryParameters, "flow");

            var resolvedNetwork = ResolveNetwork(type, network);
            var realityOptions = BuildRealityOptions(security, fingerprint, publicKey, shortId, spiderX);
            var profileName = ReadProfileName(uri);
            var host = ReadHost(uri);

            var endpoint = new VlessEndpoint(
                UserId: userId,
                Host: host,
                Port: uri.Port,
                Encryption: encryption,
                Security: security,
                Network: resolvedNetwork,
                ServerNameIndication: serverNameIndication,
                Flow: flow,
                RealityOptions: realityOptions);

            var profile = new VpnProfile(
                Name: profileName,
                SourceUri: candidate,
                Endpoint: endpoint);

            return VpnProfileParseResult.Success(profile);
        }
        catch (VpnProfileParseException exception)
        {
            return VpnProfileParseResult.Failure(exception.Message);
        }
    }

    private static RealityOptions BuildRealityOptions(
        string? security,
        string? fingerprint,
        string? publicKey,
        string? shortId,
        string? spiderX)
    {
        var hasRealityParameters =
            !string.IsNullOrWhiteSpace(fingerprint)
            || !string.IsNullOrWhiteSpace(publicKey)
            || !string.IsNullOrWhiteSpace(shortId)
            || !string.IsNullOrWhiteSpace(spiderX);

        if (hasRealityParameters
            && !string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase))
        {
            throw new VpnProfileParseException(
                "The 'fp', 'pbk', 'sid', and 'spx' parameters require security=reality.");
        }

        if (!string.IsNullOrWhiteSpace(shortId)
            && !shortId.All(character => Uri.IsHexDigit(character)))
        {
            throw new VpnProfileParseException(
                "The 'sid' parameter must contain only hexadecimal characters.");
        }

        if (!string.IsNullOrWhiteSpace(shortId) && shortId.Length % 2 != 0)
        {
            throw new VpnProfileParseException(
                "The 'sid' parameter must have an even number of hexadecimal characters.");
        }

        return hasRealityParameters || string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase)
            ? new RealityOptions(fingerprint, publicKey, shortId, spiderX)
            : RealityOptions.None;
    }

    private static string? ReadProfileName(Uri uri)
    {
        if (string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        var fragment = Uri.UnescapeDataString(uri.Fragment[1..]).Trim();

        if (string.IsNullOrWhiteSpace(fragment))
        {
            throw new VpnProfileParseException(
                "The profile label after '#' is present but empty.");
        }

        return fragment;
    }

    private static string ReadHost(Uri uri)
    {
        var host = string.IsNullOrWhiteSpace(uri.IdnHost)
            ? uri.Host
            : uri.IdnHost;

        if (string.IsNullOrWhiteSpace(host))
        {
            throw new VpnProfileParseException(
                "The VLESS URI host could not be resolved.");
        }

        return host;
    }

    private static string? ResolveNetwork(string? type, string? network)
    {
        if (!string.IsNullOrWhiteSpace(type)
            && !string.IsNullOrWhiteSpace(network)
            && !string.Equals(type, network, StringComparison.OrdinalIgnoreCase))
        {
            throw new VpnProfileParseException(
                "The 'type' and 'network' parameters conflict. Provide only one value or use matching values.");
        }

        return !string.IsNullOrWhiteSpace(type) ? type : network;
    }

    private static Dictionary<string, List<string>> ParseQueryParameters(string query)
    {
        var parameters = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(query))
        {
            return parameters;
        }

        foreach (var segment in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = segment.IndexOf('=');
            var rawName = separatorIndex >= 0 ? segment[..separatorIndex] : segment;
            var rawValue = separatorIndex >= 0 ? segment[(separatorIndex + 1)..] : string.Empty;

            var name = Uri.UnescapeDataString(rawName).Trim();

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new VpnProfileParseException(
                    "The VLESS URI contains a query parameter with an empty name.");
            }

            var value = Uri.UnescapeDataString(rawValue).Trim();

            // Silently skip unknown parameters that have empty values.
            // Some providers append placeholders like "pqv=" which carry no meaning.
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (!parameters.TryGetValue(name, out var values))
            {
                values = [];
                parameters[name] = values;
            }

            values.Add(value);
        }

        return parameters;
    }

    private static string? GetOptionalQueryParameter(
        IReadOnlyDictionary<string, List<string>> parameters,
        string parameterName)
    {
        if (!parameters.TryGetValue(parameterName, out var values))
        {
            return null;
        }

        if (values.Count == 0)
        {
            return null;
        }

        // Empty values are already filtered out in ParseQueryParameters, so this
        // check is a safety net for any future code changes.
        if (values.Any(string.IsNullOrWhiteSpace))
        {
            throw new VpnProfileParseException(
                $"The '{parameterName}' parameter is present but empty.");
        }

        var distinctValues = values
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (distinctValues.Length > 1)
        {
            throw new VpnProfileParseException(
                $"The '{parameterName}' parameter is specified more than once with different values.");
        }

        return distinctValues[0];
    }
}

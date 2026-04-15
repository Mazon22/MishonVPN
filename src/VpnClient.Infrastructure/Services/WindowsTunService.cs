using System.Net;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using VpnClient.Core.Configuration;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;

namespace VpnClient.Infrastructure.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsTunService : ITunModeService
{
    private const string DefaultToolsRelativePath = "runtime\\tools";
    private static readonly Uri DirectProbeUri = new("http://1.1.1.1/cdn-cgi/trace");

    private readonly IProcessRunner _processRunner;
    private readonly object _sync = new();
    private readonly List<ManagedRoute> _managedRoutes = [];

    public WindowsTunService(IProcessRunner processRunner)
    {
        _processRunner = processRunner;
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public TunSupportStatus GetSupportStatus(string? toolsDirectory = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new TunSupportStatus(
                IsSupported: false,
                IsElevated: false,
                WintunPresent: false,
                AdapterName: XrayRuntimeDefaults.TunAdapterName,
                ExpectedWintunDllPath: GetExpectedWintunDllPath(toolsDirectory),
                FailureReason: "TUN mode is only supported on Windows.");
        }

        var wintunPath = EnsureWintunDllAvailable(toolsDirectory);
        var isElevated = IsAdministrator();
        var wintunPresent = File.Exists(wintunPath);

        string? failureReason = null;
        if (!isElevated || !wintunPresent)
        {
            var lines = new List<string> { "TUN mode is not ready." };

            if (!isElevated)
            {
                lines.Add("Administrator rights are required on Windows because Mishon VPN must create routes and manage the Wintun adapter.");
            }

            if (!wintunPresent)
            {
                lines.Add($"{XrayRuntimeDefaults.WintunDllName} was not found.");
                lines.Add($"Place it in:{Environment.NewLine}{Path.GetDirectoryName(wintunPath)}");
            }

            failureReason = string.Join(Environment.NewLine, lines);
        }

        return new TunSupportStatus(
            IsSupported: true,
            IsElevated: isElevated,
            WintunPresent: wintunPresent,
            AdapterName: XrayRuntimeDefaults.TunAdapterName,
            ExpectedWintunDllPath: wintunPath,
            FailureReason: failureReason);
    }

    public async Task<TunSetupResult> EnableAsync(
        VpnProfile profile,
        string? toolsDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var logs = new List<string>();
        var supportStatus = GetSupportStatus(toolsDirectory);

        logs.Add($"[tun] TUN mode selected. Adapter name: {supportStatus.AdapterName}.");

        if (!supportStatus.IsReady)
        {
            logs.Add($"[tun] ERROR: {supportStatus.FailureReason}");
            return new TunSetupResult(
                IsSuccess: false,
                AdapterName: supportStatus.AdapterName,
                AdapterInterfaceIndex: null,
                RemoteServerIp: null,
                FailureReason: supportStatus.FailureReason,
                LogLines: logs);
        }

        try
        {
            var remoteServerIp = await ResolveRemoteServerIpAsync(profile.Endpoint.Host, cancellationToken);
            logs.Add($"[tun] Remote server route will be pinned via {remoteServerIp}.");

            var adapter = await WaitForAdapterAsync(supportStatus.AdapterName, cancellationToken);
            if (adapter is null)
            {
                const string failure = "Xray did not expose the Wintun adapter in time.";
                logs.Add($"[tun] ERROR: {failure}");
                return new TunSetupResult(
                    IsSuccess: false,
                    AdapterName: supportStatus.AdapterName,
                    AdapterInterfaceIndex: null,
                    RemoteServerIp: remoteServerIp,
                    FailureReason: failure,
                    LogLines: logs);
            }

            logs.Add($"[tun] Wintun adapter detected: {adapter.Name} (ifIndex {adapter.InterfaceIndex}).");

            await SetAdapterDnsAsync(adapter.InterfaceIndex, cancellationToken);
            logs.Add($"[tun] DNS routed through the TUN adapter via {XrayRuntimeDefaults.TunPrimaryDnsServer} and {XrayRuntimeDefaults.TunSecondaryDnsServer}.");

            var defaultRoute = await GetDefaultRouteAsync(cancellationToken);
            if (defaultRoute is null)
            {
                const string failure = "Could not determine the current default IPv4 route before enabling TUN mode.";
                logs.Add($"[tun] ERROR: {failure}");
                return new TunSetupResult(
                    IsSuccess: false,
                    AdapterName: supportStatus.AdapterName,
                    AdapterInterfaceIndex: adapter.InterfaceIndex,
                    RemoteServerIp: remoteServerIp,
                    FailureReason: failure,
                    LogLines: logs);
            }

            logs.Add($"[tun] Default route snapshot: ifIndex {defaultRoute.InterfaceIndex}, next hop {defaultRoute.NextHop}.");

            var routesToAdd = new[]
            {
                new ManagedRoute($"{remoteServerIp}/32", defaultRoute.InterfaceIndex, defaultRoute.NextHop),
                new ManagedRoute("0.0.0.0/1", adapter.InterfaceIndex, "0.0.0.0"),
                new ManagedRoute("128.0.0.0/1", adapter.InterfaceIndex, "0.0.0.0")
            };

            foreach (var route in routesToAdd)
            {
                await RemoveRouteAsync(route, cancellationToken, suppressErrors: true);
                await AddRouteAsync(route, cancellationToken);
                logs.Add($"[tun] Route added: {route.DestinationPrefix} via {route.NextHop} on ifIndex {route.InterfaceIndex}.");
            }

            lock (_sync)
            {
                _managedRoutes.Clear();
                _managedRoutes.AddRange(routesToAdd);
            }

            logs.Add("[tun] TUN routes are active.");

            return new TunSetupResult(
                IsSuccess: true,
                AdapterName: adapter.Name,
                AdapterInterfaceIndex: adapter.InterfaceIndex,
                RemoteServerIp: remoteServerIp,
                FailureReason: null,
                LogLines: logs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logs.Add($"[tun] ERROR: {exception.Message}");
            return new TunSetupResult(
                IsSuccess: false,
                AdapterName: supportStatus.AdapterName,
                AdapterInterfaceIndex: null,
                RemoteServerIp: null,
                FailureReason: exception.Message,
                LogLines: logs);
        }
    }

    public async Task<bool> ProbeInternetAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            UseCookies = false
        };

        using var httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, DirectProbeUri);
        request.Headers.UserAgent.ParseAdd("MishonVPN/1.0");

        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);

        return payload.Contains("ip=", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<TunCleanupResult> CleanupAsync(
        VpnProfile? profile = null,
        CancellationToken cancellationToken = default)
    {
        var logs = new List<string>();

        if (!OperatingSystem.IsWindows())
        {
            logs.Add("[tun] Cleanup skipped because TUN mode is only supported on Windows.");
            return new TunCleanupResult(
                IsSuccess: true,
                RoutesRemoved: true,
                AdapterReleased: true,
                StaleStateDetected: false,
                RequiresElevationForCompleteCleanup: false,
                FailureReason: null,
                LogLines: logs);
        }

        ManagedRoute[] routes;
        lock (_sync)
        {
            routes = _managedRoutes.ToArray();
            _managedRoutes.Clear();
        }

        var adapter = await FindAdapterAsync(XrayRuntimeDefaults.TunAdapterName, cancellationToken);
        if (adapter is not null)
        {
            var splitRoutes = new[]
            {
                new ManagedRoute("0.0.0.0/1", adapter.InterfaceIndex, "0.0.0.0"),
                new ManagedRoute("128.0.0.0/1", adapter.InterfaceIndex, "0.0.0.0")
            };

            routes = routes
                .Concat(splitRoutes)
                .GroupBy(route => new { route.DestinationPrefix, route.InterfaceIndex, route.NextHop })
                .Select(group => group.First())
                .ToArray();
        }

        if (profile is not null)
        {
            try
            {
                var remoteServerIp = await ResolveRemoteServerIpAsync(profile.Endpoint.Host, cancellationToken);
                var hostRoutes = await FindRoutesByDestinationAsync($"{remoteServerIp}/32", cancellationToken);
                routes = routes
                    .Concat(hostRoutes)
                    .GroupBy(route => new { route.DestinationPrefix, route.InterfaceIndex, route.NextHop })
                    .Select(group => group.First())
                    .ToArray();
            }
            catch (Exception exception)
            {
                logs.Add($"[tun] WARNING: Could not resolve the saved remote endpoint for stale host-route cleanup: {exception.Message}");
            }
        }

        if (routes.Length == 0 && adapter is null)
        {
            logs.Add("[tun] No stale TUN state detected.");
            return new TunCleanupResult(
                IsSuccess: true,
                RoutesRemoved: true,
                AdapterReleased: true,
                StaleStateDetected: false,
                RequiresElevationForCompleteCleanup: false,
                FailureReason: null,
                LogLines: logs);
        }

        var staleStateDetected = true;
        var isElevated = IsAdministrator();
        var routesRemoved = true;
        foreach (var route in routes.Reverse())
        {
            try
            {
                var removed = await RemoveRouteAsync(route, cancellationToken, suppressErrors: true);
                if (removed)
                {
                    logs.Add($"[tun] Route removed: {route.DestinationPrefix} on ifIndex {route.InterfaceIndex}.");
                }
                else
                {
                    routesRemoved = false;
                    logs.Add($"[tun] WARNING: Route still present after cleanup attempt: {route.DestinationPrefix} on ifIndex {route.InterfaceIndex}.");
                }
            }
            catch (Exception exception)
            {
                routesRemoved = false;
                logs.Add($"[tun] WARNING: Failed to remove route {route.DestinationPrefix}: {exception.Message}");
            }
        }

        var adapterReleased = true;
        try
        {
            if (adapter is null)
            {
                logs.Add("[tun] TUN released (adapter no longer present).");
            }
            else if (isElevated)
            {
                await ResetAdapterDnsAsync(adapter.InterfaceIndex, cancellationToken);
                logs.Add("[tun] TUN DNS settings cleared.");
                await RemoveAdapterAsync(adapter.Name, cancellationToken);
                logs.Add("[tun] TUN released (adapter removed).");
            }
            else
            {
                adapterReleased = false;
                logs.Add("[tun] WARNING: TUN adapter is still present and administrator rights are required to remove it.");
            }
        }
        catch (Exception exception)
        {
            adapterReleased = false;
            logs.Add($"[tun] WARNING: Failed to remove TUN adapter: {exception.Message}");
        }

        var isSuccess = routesRemoved && adapterReleased;
        var requiresElevationForCompleteCleanup =
            staleStateDetected
            && !isElevated
            && (!routesRemoved || !adapterReleased);

        return new TunCleanupResult(
            IsSuccess: isSuccess,
            RoutesRemoved: routesRemoved,
            AdapterReleased: adapterReleased,
            StaleStateDetected: staleStateDetected,
            RequiresElevationForCompleteCleanup: requiresElevationForCompleteCleanup,
            FailureReason: isSuccess
                ? null
                : requiresElevationForCompleteCleanup
                    ? "Mishon VPN found leftover TUN state, but Administrator rights are required to finish cleanup."
                    : "Some TUN cleanup steps did not complete successfully.",
            LogLines: logs);
    }

    private static string GetExpectedWintunDllPath(string? toolsDirectory)
    {
        var effectiveToolsDirectory = string.IsNullOrWhiteSpace(toolsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, DefaultToolsRelativePath)
            : toolsDirectory;

        return Path.Combine(effectiveToolsDirectory, XrayRuntimeDefaults.WintunDllName);
    }

    private static string EnsureWintunDllAvailable(string? toolsDirectory)
    {
        var expectedPath = GetExpectedWintunDllPath(toolsDirectory);
        if (File.Exists(expectedPath))
        {
            return expectedPath;
        }

        foreach (var candidate in EnumerateFallbackWintunCandidates(expectedPath))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var destinationDirectory = Path.GetDirectoryName(expectedPath);
                if (!string.IsNullOrWhiteSpace(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                }

                File.Copy(candidate, expectedPath, overwrite: false);
                break;
            }
            catch
            {
                // Best effort only. The caller still gets the final expected path.
            }
        }

        return expectedPath;
    }

    private static IEnumerable<string> EnumerateFallbackWintunCandidates(string expectedPath)
    {
        yield return Path.Combine(AppContext.BaseDirectory, XrayRuntimeDefaults.WintunDllName);
        yield return Path.Combine(Environment.CurrentDirectory, DefaultToolsRelativePath, XrayRuntimeDefaults.WintunDllName);
        yield return Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            DefaultToolsRelativePath,
            XrayRuntimeDefaults.WintunDllName));
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static async Task<string> ResolveRemoteServerIpAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var parsedIp) && parsedIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return parsedIp.ToString();
        }

        var addresses = await Dns.GetHostAddressesAsync(host).WaitAsync(cancellationToken);
        var ipv4 = addresses.FirstOrDefault(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        if (ipv4 is null)
        {
            throw new InvalidOperationException($"The remote host '{host}' did not resolve to an IPv4 address.");
        }

        return ipv4.ToString();
    }

    private async Task<NetAdapterInfo?> WaitForAdapterAsync(string adapterName, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var adapter = await FindAdapterAsync(adapterName, cancellationToken);
            if (adapter is not null)
            {
                return adapter;
            }

            await Task.Delay(300, cancellationToken);
        }

        return null;
    }

    private async Task<NetAdapterInfo?> FindAdapterAsync(string adapterName, CancellationToken cancellationToken)
    {
        var script = $$"""
            $adapter = Get-NetAdapter -IncludeHidden -Name '{{adapterName}}' -ErrorAction SilentlyContinue |
                Select-Object -First 1 Name, InterfaceDescription, ifIndex, Status
            if ($null -eq $adapter) {
                $adapter = Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
                    Where-Object {
                        $_.Name -like '*{{adapterName}}*' -or
                        $_.InterfaceDescription -like '*{{adapterName}}*' -or
                        $_.Name -like '*Wintun*' -or
                        $_.InterfaceDescription -like '*Wintun*' -or
                        $_.Name -like '*Mishon*' -or
                        $_.InterfaceDescription -like '*Mishon*'
                    } |
                    Sort-Object ifIndex -Descending |
                    Select-Object -First 1 Name, InterfaceDescription, ifIndex, Status
            }
            if ($null -eq $adapter) { return }
            $adapter | ConvertTo-Json -Compress
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0 || string.IsNullOrWhiteSpace(output.StandardOutput))
        {
            return null;
        }

        using var document = JsonDocument.Parse(output.StandardOutput.Trim());
        var root = document.RootElement;
        var resolvedName =
            root.TryGetProperty("Name", out var nameElement)
                ? nameElement.GetString()
                : null;
        var interfaceDescription =
            root.TryGetProperty("InterfaceDescription", out var descriptionElement)
                ? descriptionElement.GetString()
                : null;

        return new NetAdapterInfo(
            Name: !string.IsNullOrWhiteSpace(resolvedName)
                ? resolvedName
                : !string.IsNullOrWhiteSpace(interfaceDescription)
                    ? interfaceDescription
                    : adapterName,
            InterfaceIndex: root.GetProperty("ifIndex").GetInt32(),
            Status: root.TryGetProperty("Status", out var statusElement)
                ? statusElement.GetString() ?? string.Empty
                : string.Empty);
    }

    private async Task<DefaultRouteInfo?> GetDefaultRouteAsync(CancellationToken cancellationToken)
    {
        const string script = """
            $route = Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
                Where-Object { $_.NextHop -and $_.NextHop -ne '0.0.0.0' } |
                Sort-Object RouteMetric, InterfaceMetric |
                Select-Object -First 1 ifIndex, NextHop, InterfaceAlias, RouteMetric, InterfaceMetric
            if ($null -eq $route) { return }
            $route | ConvertTo-Json -Compress
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0 || string.IsNullOrWhiteSpace(output.StandardOutput))
        {
            return null;
        }

        using var document = JsonDocument.Parse(output.StandardOutput.Trim());
        var root = document.RootElement;
        return new DefaultRouteInfo(
            InterfaceIndex: root.GetProperty("ifIndex").GetInt32(),
            NextHop: root.GetProperty("NextHop").GetString() ?? string.Empty,
            InterfaceAlias: root.TryGetProperty("InterfaceAlias", out var aliasElement)
                ? aliasElement.GetString() ?? string.Empty
                : string.Empty);
    }

    private async Task AddRouteAsync(
        ManagedRoute route,
        CancellationToken cancellationToken)
    {
        var script = $$"""
            New-NetRoute -DestinationPrefix '{{route.DestinationPrefix}}' -InterfaceIndex {{route.InterfaceIndex}} -NextHop '{{route.NextHop}}' -RouteMetric 5 -PolicyStore ActiveStore -ErrorAction Stop | Out-Null
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Route add failed for {route.DestinationPrefix}: {GetProcessError(output)}");
        }
    }

    private async Task<bool> RemoveRouteAsync(
        ManagedRoute route,
        CancellationToken cancellationToken,
        bool suppressErrors)
    {
        var script = $$"""
            Remove-NetRoute -DestinationPrefix '{{route.DestinationPrefix}}' -InterfaceIndex {{route.InterfaceIndex}} -NextHop '{{route.NextHop}}' -Confirm:$false -ErrorAction {{(suppressErrors ? "SilentlyContinue" : "Stop")}} | Out-Null
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (!suppressErrors && output.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Route delete failed for {route.DestinationPrefix}: {GetProcessError(output)}");
        }

        var stillExists = await RouteExistsAsync(route, cancellationToken);
        if (!suppressErrors && stillExists)
        {
            throw new InvalidOperationException(
                $"Route delete verification failed for {route.DestinationPrefix}: the route is still present.");
        }

        return !stillExists;
    }

    private async Task RemoveAdapterAsync(string adapterName, CancellationToken cancellationToken)
    {
        var script = $$"""
            Remove-NetAdapter -Name '{{adapterName}}' -IncludeHidden -Confirm:$false -ErrorAction Stop | Out-Null
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0)
        {
            throw new InvalidOperationException(GetProcessError(output));
        }
    }

    private async Task SetAdapterDnsAsync(int interfaceIndex, CancellationToken cancellationToken)
    {
        var script = $$"""
            Set-DnsClientServerAddress -InterfaceIndex {{interfaceIndex}} -ServerAddresses @('{{XrayRuntimeDefaults.TunPrimaryDnsServer}}','{{XrayRuntimeDefaults.TunSecondaryDnsServer}}') -ErrorAction Stop | Out-Null
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0)
        {
            throw new InvalidOperationException($"Failed to set TUN DNS servers: {GetProcessError(output)}");
        }
    }

    private async Task ResetAdapterDnsAsync(int interfaceIndex, CancellationToken cancellationToken)
    {
        var script = $$"""
            Set-DnsClientServerAddress -InterfaceIndex {{interfaceIndex}} -ResetServerAddresses -ErrorAction SilentlyContinue | Out-Null
            """;

        await RunPowerShellAsync(script, cancellationToken);
    }

    private async Task<IReadOnlyList<ManagedRoute>> FindRoutesByDestinationAsync(
        string destinationPrefix,
        CancellationToken cancellationToken)
    {
        var script = $$"""
            $routes = Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '{{destinationPrefix}}' -ErrorAction SilentlyContinue |
                Select-Object DestinationPrefix, InterfaceIndex, NextHop
            if ($null -eq $routes) { return }
            $routes | ConvertTo-Json -Compress
            """;

        var output = await RunPowerShellAsync(script, cancellationToken);
        if (output.ExitCode != 0 || string.IsNullOrWhiteSpace(output.StandardOutput))
        {
            return [];
        }

        using var document = JsonDocument.Parse(output.StandardOutput.Trim());
        var root = document.RootElement;
        var routes = new List<ManagedRoute>();

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var routeElement in root.EnumerateArray())
            {
                routes.Add(ParseManagedRoute(routeElement));
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            routes.Add(ParseManagedRoute(root));
        }

        return routes;
    }

    private async Task<bool> RouteExistsAsync(
        ManagedRoute route,
        CancellationToken cancellationToken)
    {
        var routes = await FindRoutesByDestinationAsync(route.DestinationPrefix, cancellationToken);
        return routes.Any(existingRoute =>
            existingRoute.InterfaceIndex == route.InterfaceIndex
            && string.Equals(existingRoute.NextHop, route.NextHop, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ProcessExecutionResult> RunPowerShellAsync(
        string script,
        CancellationToken cancellationToken)
    {
        var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await _processRunner.RunAsync(
            new ProcessExecutionRequest(
                FileName: "powershell.exe",
                Arguments: $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedScript}"),
            cancellationToken);
    }

    private static string GetProcessError(ProcessExecutionResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.StandardError))
        {
            return result.StandardError.Trim();
        }

        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return result.StandardOutput.Trim();
        }

        return $"process exit code {result.ExitCode}";
    }

    private static ManagedRoute ParseManagedRoute(JsonElement routeElement)
    {
        return new ManagedRoute(
            DestinationPrefix: routeElement.GetProperty("DestinationPrefix").GetString() ?? string.Empty,
            InterfaceIndex: routeElement.GetProperty("InterfaceIndex").GetInt32(),
            NextHop: routeElement.GetProperty("NextHop").GetString() ?? "0.0.0.0");
    }

    private sealed record ManagedRoute(
        string DestinationPrefix,
        int InterfaceIndex,
        string NextHop);

    private sealed record DefaultRouteInfo(
        int InterfaceIndex,
        string NextHop,
        string InterfaceAlias);

    private sealed record NetAdapterInfo(
        string Name,
        int InterfaceIndex,
        string Status);
}

using System.Diagnostics;
using VpnClient.Core.Configuration;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.Utilities;

namespace VpnClient.Infrastructure.Services;

public sealed class StartupRecoveryService : IStartupRecoveryService
{
    private readonly ISettingsService _settingsService;
    private readonly ISystemProxyService _systemProxyService;
    private readonly ITunModeService _tunModeService;
    private readonly IVpnProfileParser _vpnProfileParser;

    public StartupRecoveryService(
        ISettingsService settingsService,
        ISystemProxyService systemProxyService,
        ITunModeService tunModeService,
        IVpnProfileParser vpnProfileParser)
    {
        _settingsService = settingsService;
        _systemProxyService = systemProxyService;
        _tunModeService = tunModeService;
        _vpnProfileParser = vpnProfileParser;
    }

    public async Task<StartupRecoveryResult> RecoverAsync(CancellationToken cancellationToken = default)
    {
        var logs = new List<string>();
        var settings = await _settingsService.LoadAsync(cancellationToken);
        var proxyOptions = CreateLocalProxyOptions(settings);
        var savedProfile = TryParseSavedProfile(settings.ProfileVlessUri);
        var xrayPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "runtime", "tools", "xray.exe"));
        var hasIncompleteTunCleanupWarning = false;
        string? incompleteTunCleanupWarning = null;

        logs.Add("[startup] Checking for stale Mishon VPN runtime state...");

        foreach (var port in new[] { proxyOptions.SocksPort, proxyOptions.HttpPort, XrayRuntimeDefaults.MetricsPort })
        {
            var pid = PortKiller.FindProcessListeningOnPort(port);
            if (pid == 0)
            {
                continue;
            }

            if (TryGetOwnedProcess(pid, xrayPath, out var process))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(cancellationToken);
                    logs.Add($"[startup] Released stale Mishon runtime listener on port {port} (PID {pid}).");
                }
                catch (Exception exception)
                {
                    logs.Add($"[startup] WARNING: Failed to stop stale Mishon runtime on port {port}: {exception.Message}");
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        if (_systemProxyService.IsSupported)
        {
            var currentProxyState = await _systemProxyService.GetCurrentAsync(cancellationToken);
            var localHttpEndpoint = proxyOptions.HttpProxyEndpoint;

            if (settings.PendingSystemProxyRestore)
            {
                if (currentProxyState.MatchesEndpoint(localHttpEndpoint))
                {
                    await _systemProxyService.SetStateAsync(
                        new SystemProxyState(
                            settings.PreviousSystemProxyEnabled,
                            settings.PreviousSystemProxyServer),
                        cancellationToken);

                    logs.Add("[startup] Restored the previous WinINET proxy state after a stale Mishon session.");
                }
                else
                {
                    logs.Add("[startup] Pending proxy restore was cleared because the current WinINET proxy no longer points to Mishon.");
                }

                settings = settings with
                {
                    PendingSystemProxyRestore = false,
                    PreviousSystemProxyEnabled = false,
                    PreviousSystemProxyServer = null
                };

                await _settingsService.SaveAsync(settings, cancellationToken);
            }
            else if (currentProxyState.MatchesEndpoint(localHttpEndpoint))
            {
                await _systemProxyService.SetEnabledAsync(false, cancellationToken: cancellationToken);
                logs.Add("[startup] Disabled a stale WinINET proxy that still pointed to Mishon's local HTTP endpoint.");
            }
        }

        if (_tunModeService.IsSupported)
        {
            var tunCleanup = await _tunModeService.CleanupAsync(savedProfile, cancellationToken);
            foreach (var logLine in tunCleanup.LogLines)
            {
                logs.Add(logLine.Replace("[tun]", "[startup]"));
            }

            if (tunCleanup.StaleStateDetected && tunCleanup.RequiresElevationForCompleteCleanup)
            {
                hasIncompleteTunCleanupWarning = true;
                incompleteTunCleanupWarning =
                    "Mishon VPN found leftover TUN routes or adapter state from an earlier session, " +
                    "but Windows requires Administrator rights to finish cleanup. Restart Mishon VPN as Administrator " +
                    "to fully release the TUN adapter and routes.";
                logs.Add("[startup] startup cleanup incomplete: elevation required");
                logs.Add($"[startup] WARNING: {incompleteTunCleanupWarning}");
            }
        }

        logs.Add("[startup] Stale-state recovery completed.");
        return new StartupRecoveryResult(
            LogLines: logs,
            HasIncompleteTunCleanupWarning: hasIncompleteTunCleanupWarning,
            IncompleteTunCleanupWarning: incompleteTunCleanupWarning,
            RequiresAdministratorForTunCleanup: hasIncompleteTunCleanupWarning);
    }

    private static bool TryGetOwnedProcess(uint pid, string expectedXrayPath, out Process process)
    {
        process = null!;

        try
        {
            process = Process.GetProcessById((int)pid);
            var processPath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(processPath))
            {
                process.Dispose();
                return false;
            }

            return string.Equals(
                Path.GetFullPath(processPath),
                expectedXrayPath,
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            process?.Dispose();
            return false;
        }
    }

    private static LocalProxyOptions CreateLocalProxyOptions(AppSettingsSnapshot settings)
    {
        var socksPort = settings.SocksProxyPort is > 0 and <= 65535
            ? settings.SocksProxyPort
            : LocalProxyOptions.Default.SocksPort;
        var httpPort = settings.HttpProxyPort is > 0 and <= 65535
            ? settings.HttpProxyPort
            : LocalProxyOptions.Default.HttpPort;

        return new LocalProxyOptions(
            ListenAddress: LocalProxyOptions.Default.ListenAddress,
            SocksPort: socksPort,
            HttpPort: httpPort);
    }

    private VpnProfile? TryParseSavedProfile(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return null;
        }

        var result = _vpnProfileParser.TryParse(rawUri);
        return result is { IsSuccess: true, Profile: not null } ? result.Profile : null;
    }
}

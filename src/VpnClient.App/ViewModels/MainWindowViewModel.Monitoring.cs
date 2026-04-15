using CommunityToolkit.Mvvm.ComponentModel;
using VpnClient.Core.Configuration;
using VpnClient.Core.Models;

namespace VpnClient.App.ViewModels;

public partial class MainWindowViewModel
{
    [ObservableProperty]
    private string uploadSpeedText = "0 B/s";

    [ObservableProperty]
    private string downloadSpeedText = "0 B/s";

    [ObservableProperty]
    private string sessionUploadText = "0 B";

    [ObservableProperty]
    private string sessionDownloadText = "0 B";

    [ObservableProperty]
    private string exitIpText = "Unknown";

    [ObservableProperty]
    private string vpnCountryText = "Unknown";

    [ObservableProperty]
    private string vpnCountryFlag = "--";

    private void StartConnectionMonitoring(LocalProxyOptions proxyOptions, CancellationToken cancellationToken)
    {
        StartTrafficMonitoring();
        StartRuntimeConnectionsMonitoring();
        _ = ResolveExitInfoAsync(proxyOptions, cancellationToken);
    }

    private void StartTrafficMonitoring()
    {
        if (_trafficStatsService is null)
        {
            AppendLog("[stats] WARNING: Traffic stats service is unavailable.");
            ResetTrafficDisplay();
            return;
        }

        _trafficStatsService.Reset();
        _trafficStatsService.StartPolling(
            TimeSpan.FromSeconds(1),
            SelectedConnectionMode,
            _activeTunAdapterName ?? XrayRuntimeDefaults.TunAdapterName,
            _activeTunAdapterInterfaceIndex);
        ApplyTrafficStatsSnapshot();
    }

    private void StopConnectionMonitoring(bool resetSessionCounters)
    {
        StopRuntimeConnectionsMonitoring();

        if (_trafficStatsService is not null)
        {
            _trafficStatsService.StopPolling();

            if (resetSessionCounters)
            {
                _trafficStatsService.Reset();
            }
        }

        if (resetSessionCounters)
        {
            ResetTrafficDisplay();
            ResetExitInfoDisplay();
        }
        else
        {
            UploadSpeedText = "0 B/s";
            DownloadSpeedText = "0 B/s";
        }
    }

    private void ResetConnectionTelemetryDisplay()
    {
        ResetTrafficDisplay();
        ResetExitInfoDisplay();
        ResetUtilityPaneState();
    }

    private void ApplyTrafficStatsSnapshot()
    {
        if (_trafficStatsService is null)
        {
            ResetTrafficDisplay();
            return;
        }

        UploadText = FormatBytes(_trafficStatsService.UploadBytes);
        DownloadText = FormatBytes(_trafficStatsService.DownloadBytes);
        SessionUploadText = UploadText;
        SessionDownloadText = DownloadText;
        UploadSpeedText = FormatBytesPerSecond(_trafficStatsService.UploadBytesPerSecond);
        DownloadSpeedText = FormatBytesPerSecond(_trafficStatsService.DownloadBytesPerSecond);
        AppendTrafficHistorySample(_trafficStatsService.DownloadBytesPerSecond, _trafficStatsService.UploadBytesPerSecond);
    }

    private async Task ResolveExitInfoAsync(LocalProxyOptions proxyOptions, CancellationToken cancellationToken)
    {
        if (_vpnExitInfoService is null)
        {
            AppendLog("[exit] WARNING: Exit IP service is unavailable.");
            ResetExitInfoDisplay();
            return;
        }

        try
        {
            AppendLog($"[exit] Exit IP lookup started through local HTTP proxy {proxyOptions.HttpProxyEndpoint}.");
            var exitInfo = await _vpnExitInfoService.ResolveAsync(proxyOptions, cancellationToken);

            if (!exitInfo.HasExitIp)
            {
                ResetExitInfoDisplay();
                AppendLog($"[exit] WARNING: Exit IP lookup failed: {DisplayValueOrPlaceholder(exitInfo.FailureReason)}");
                return;
            }

            ExitIpText = exitInfo.IpAddress;
            AppendLog($"[exit] Exit IP detected: {exitInfo.IpAddress}");

            AppendLog($"[exit] Country lookup started for {exitInfo.IpAddress}.");

            if (exitInfo.HasCountry)
            {
                VpnCountryText = exitInfo.CountryName;
                AppendLog($"[exit] Country detected: {exitInfo.CountryName} ({exitInfo.CountryCode}).");
            }
            else
            {
                VpnCountryText = "Unknown";
                AppendLog("[exit] WARNING: Country lookup failed. Exit IP is known, but the country could not be resolved.");
            }

            if (exitInfo.HasFlag)
            {
                VpnCountryFlag = exitInfo.FlagEmoji;
                AppendLog($"[exit] Flag resolved: {exitInfo.FlagEmoji}");
            }
            else
            {
                VpnCountryFlag = "--";
                AppendLog("[exit] WARNING: Flag could not be resolved for the detected country.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("[exit] Exit IP lookup cancelled.");
        }
        catch (Exception exception)
        {
            ResetExitInfoDisplay();
            AppendLog($"[exit] WARNING: Exit IP lookup failed: {exception.Message}");
        }
    }

    private void ResetTrafficDisplay()
    {
        UploadText = "0 B";
        DownloadText = "0 B";
        SessionUploadText = "0 B";
        SessionDownloadText = "0 B";
        UploadSpeedText = "0 B/s";
        DownloadSpeedText = "0 B/s";
    }

    private void ResetExitInfoDisplay()
    {
        ExitIpText = "Unknown";
        VpnCountryText = "Unknown";
        VpnCountryFlag = "--";
    }

    private static string FormatBytesPerSecond(double bytesPerSecond)
    {
        if (bytesPerSecond < 1024)
        {
            return $"{bytesPerSecond:0} B/s";
        }

        if (bytesPerSecond < 1024 * 1024)
        {
            return $"{bytesPerSecond / 1024.0:0.0} KB/s";
        }

        if (bytesPerSecond < 1024 * 1024 * 1024)
        {
            return $"{bytesPerSecond / (1024.0 * 1024):0.0} MB/s";
        }

        return $"{bytesPerSecond / (1024.0 * 1024 * 1024):0.00} GB/s";
    }

    private string BuildMonitoringSummary()
    {
        return string.Join(
            Environment.NewLine,
            [
                $"Traffic stats source: {XrayRuntimeDefaults.MetricsVarsUrl}",
                $"Current upload speed: {UploadSpeedText}",
                $"Current download speed: {DownloadSpeedText}",
                $"Session upload: {SessionUploadText}",
                $"Session download: {SessionDownloadText}",
                $"Exit IP: {ExitIpText}",
                $"VPN country: {VpnCountryText}",
                $"Flag: {VpnCountryFlag}"
            ]);
    }
}

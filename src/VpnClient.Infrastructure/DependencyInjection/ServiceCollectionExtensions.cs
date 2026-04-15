using Microsoft.Extensions.DependencyInjection;
using VpnClient.Core.Interfaces;
using VpnClient.Infrastructure.Services;
using VpnClient.Infrastructure.Settings;
using VpnClient.Infrastructure.Windows;

namespace VpnClient.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVpnClientInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IAppSettingsStore, JsonAppSettingsStore>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IConnectionProbeService, ConnectionProbeService>();
        services.AddSingleton<IXrayProcessService, XrayProcessService>();
        services.AddSingleton<ISystemProxyService, WindowsProxyService>();
        services.AddSingleton<IVpnProfileParser, VlessUriParser>();
        services.AddSingleton<IXrayConfigBuilder, XrayConfigBuilder>();
        services.AddSingleton<IVpnSessionService, PlaceholderVpnSessionService>();
        services.AddSingleton<IXrayTrafficStatsService, XrayTrafficStatsService>();
        services.AddSingleton<IVpnExitInfoService, VpnExitInfoService>();
        services.AddSingleton<ITunModeService, WindowsTunService>();
        services.AddSingleton<IRuntimeFlowMonitorService, WindowsRuntimeFlowMonitorService>();
        services.AddSingleton<IStartupRecoveryService, StartupRecoveryService>();

        return services;
    }
}

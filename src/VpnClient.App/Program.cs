using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using VpnClient.App.DependencyInjection;
using VpnClient.App.Services;
using VpnClient.Infrastructure.DependencyInjection;

namespace VpnClient.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        SingleInstanceManager.SignalRestartReadyIfRequested(args);

        using var singleInstanceManager = SingleInstanceManager.HasWaitForPrimaryExitFlag(args)
            ? SingleInstanceManager.CreateWaitingForPrimaryRelease(
                TimeSpan.FromSeconds(12),
                TimeSpan.FromMilliseconds(75))
            : SingleInstanceManager.Create();

        if (!singleInstanceManager.IsPrimaryInstance)
        {
            singleInstanceManager.SignalPrimaryInstance();
            return;
        }

        ServiceRegistry.Initialize(BuildServices(singleInstanceManager));

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        ServiceRegistry.DisposeCurrentAsync().AsTask().GetAwaiter().GetResult();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
    }

    private static ServiceProvider BuildServices(SingleInstanceManager singleInstanceManager)
    {
        var services = new ServiceCollection();

        services.AddSingleton(singleInstanceManager);
        services.AddVpnClientInfrastructure();
        services.AddVpnClientApplication();

        return services.BuildServiceProvider(validateScopes: true);
    }
}

using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using VpnClient.App.DependencyInjection;
using VpnClient.Infrastructure.DependencyInjection;

namespace VpnClient.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ServiceRegistry.Initialize(BuildServices());

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        ServiceRegistry.DisposeCurrent();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
    }

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        services.AddVpnClientInfrastructure();
        services.AddVpnClientApplication();

        return services.BuildServiceProvider(validateScopes: true);
    }
}

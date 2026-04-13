using Microsoft.Extensions.DependencyInjection;
using VpnClient.App.Services;
using VpnClient.App.ViewModels;
using VpnClient.App.Views;

namespace VpnClient.App.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddVpnClientApplication(this IServiceCollection services)
    {
        services.AddSingleton<IClipboardService, AvaloniaClipboardService>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        return services;
    }
}

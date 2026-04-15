using Microsoft.Extensions.DependencyInjection;

namespace VpnClient.App.DependencyInjection;

public static class ServiceRegistry
{
    private static ServiceProvider? _current;

    public static IServiceProvider Current =>
        _current ?? throw new InvalidOperationException("The service provider has not been initialized.");

    public static void Initialize(ServiceProvider serviceProvider)
    {
        _current = serviceProvider;
    }

    public static async ValueTask DisposeCurrentAsync()
    {
        if (_current is not null)
        {
            await _current.DisposeAsync();
        }

        _current = null;
    }
}

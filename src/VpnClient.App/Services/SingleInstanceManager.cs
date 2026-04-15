using System.Threading;

namespace VpnClient.App.Services;

public sealed class SingleInstanceManager : IDisposable
{
    private const string MutexName = @"Local\MishonVPN.SingleInstance";
    private const string ShowWindowEventName = @"Local\MishonVPN.ShowWindow";
    private const string RestartReadyEventPrefix = @"Local\MishonVPN.RestartReady.";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showWindowSignal;
    private readonly bool _isPrimaryInstance;
    private RegisteredWaitHandle? _registeredWait;
    private bool _disposed;

    private SingleInstanceManager(Mutex mutex, EventWaitHandle showWindowSignal, bool isPrimaryInstance)
    {
        _mutex = mutex;
        _showWindowSignal = showWindowSignal;
        _isPrimaryInstance = isPrimaryInstance;
    }

    public bool IsPrimaryInstance => _isPrimaryInstance;

    public static SingleInstanceManager Create()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        var showWindowSignal = new EventWaitHandle(
            initialState: false,
            mode: EventResetMode.AutoReset,
            name: ShowWindowEventName);

        return new SingleInstanceManager(mutex, showWindowSignal, createdNew);
    }

    public static SingleInstanceManager CreateWaitingForPrimaryRelease(
        TimeSpan waitTimeout,
        TimeSpan? retryDelay = null)
    {
        var delay = retryDelay ?? TimeSpan.FromMilliseconds(250);
        var deadline = DateTime.UtcNow + waitTimeout;

        while (true)
        {
            var manager = Create();
            if (manager.IsPrimaryInstance || DateTime.UtcNow >= deadline)
            {
                return manager;
            }

            manager.Dispose();
            Thread.Sleep(delay);
        }
    }

    public static string BuildRestartReadyEventName(string token)
    {
        return RestartReadyEventPrefix + token;
    }

    public static void SignalRestartReadyIfRequested(string[] args)
    {
        var token = TryGetRestartSignalToken(args);
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        using var signal = new EventWaitHandle(
            initialState: false,
            mode: EventResetMode.AutoReset,
            name: BuildRestartReadyEventName(token));
        signal.Set();
    }

    public static bool HasWaitForPrimaryExitFlag(string[] args)
    {
        return args.Any(arg => string.Equals(arg, "--wait-for-primary-exit", StringComparison.OrdinalIgnoreCase));
    }

    private static string? TryGetRestartSignalToken(string[] args)
    {
        const string prefix = "--restart-signal=";

        foreach (var arg in args)
        {
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return arg[prefix.Length..];
            }
        }

        return null;
    }

    public void SignalPrimaryInstance()
    {
        if (_disposed || _isPrimaryInstance)
        {
            return;
        }

        _showWindowSignal.Set();
    }

    public void RegisterShowWindowRequest(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (_disposed || !_isPrimaryInstance || _registeredWait is not null)
        {
            return;
        }

        _registeredWait = ThreadPool.RegisterWaitForSingleObject(
            _showWindowSignal,
            static (state, _) =>
            {
                if (state is Action action)
                {
                    action();
                }
            },
            callback,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _registeredWait?.Unregister(null);
        _showWindowSignal.Dispose();

        if (_isPrimaryInstance)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }
}

using System.Diagnostics;
using System.Text;
using VpnClient.Core.Interfaces;
using VpnClient.Core.Models;
using VpnClient.Infrastructure.Utilities;

namespace VpnClient.Infrastructure.Services;

public sealed class XrayProcessService : IXrayProcessService, IAsyncDisposable
{
    private const string XrayExecutableName = "xray.exe";
    private const string DefaultToolsRelativePath = "runtime\\tools";

    private readonly object _lock = new();
    private Process? _process;
    private XrayProcessState _state;
    private bool _disposed;
    private bool _stopRequested;

    public XrayProcessState State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    public event Action<XrayProcessState>? StateChanged;

    public event Action<string>? LogLineReceived;

    public async Task StartAsync(
        string configPath,
        string? toolsDirectory = null,
        int[]? portsToFreeze = null,
        CancellationToken cancellationToken = default)
    {
        bool disposed;
        lock (_lock)
        {
            disposed = _disposed;
        }

        if (disposed)
        {
            throw new ObjectDisposedException(nameof(XrayProcessService));
        }

        if (string.IsNullOrWhiteSpace(configPath))
        {
            throw new ArgumentException("Config path must not be empty.", nameof(configPath));
        }

        lock (_lock)
        {
            if (_state == XrayProcessState.Running || _state == XrayProcessState.Starting)
            {
                throw new InvalidOperationException(
                    "Xray process is already running. Stop it before starting again.");
            }

            _stopRequested = false;
        }

        // Kill any orphaned xray.exe processes first
        PortKiller.KillProcessesByName("xray");
        await Task.Delay(200, cancellationToken);

        if (portsToFreeze is { Length: > 0 })
        {
            foreach (var port in portsToFreeze)
            {
                var freed = await PortKiller.TryFreePortAsync(port, cancellationToken);
                if (freed)
                {
                    EmitLog($"[xray] Port {port} is available.");
                }
                else
                {
                    EmitLog($"[xray] WARNING: Failed to free port {port}. Xray may fail to start.");
                }
            }
        }

        var xrayPath = ResolveXrayExecutable(toolsDirectory);

        if (!File.Exists(xrayPath))
        {
            var errorMessage = $"Xray executable not found at '{xrayPath}'. " +
                               $"Place xray.exe in the tools directory (default: '{toolsDirectory ?? Path.Combine(AppContext.BaseDirectory, DefaultToolsRelativePath)}').";
            SetState(XrayProcessState.Error);
            EmitLog($"[xray] ERROR: {errorMessage}");
            throw new FileNotFoundException(errorMessage, xrayPath);
        }

        SetState(XrayProcessState.Starting);
        EmitLog($"[xray] Launching xray.exe with config: {configPath}");

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = xrayPath,
                Arguments = $"-config \"{configPath}\"",
                WorkingDirectory = Path.GetDirectoryName(xrayPath) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            process.Exited += (_, _) => OnProcessExited(process, linkedCts);

            if (!process.Start())
            {
                SetState(XrayProcessState.Error);
                EmitLog("[xray] ERROR: Process.Start returned false.");
                throw new InvalidOperationException($"Process '{xrayPath}' could not be started.");
            }

            lock (_lock)
            {
                _process = process;
            }

            _ = Task.Run(() => StreamOutput(process.StandardOutput, "[out]"));
            _ = Task.Run(() => StreamOutput(process.StandardError, "[err]"));

            await Task.Delay(500, cancellationToken);

            int exitCode;
            bool exited;
            try
            {
                exited = process.HasExited;
                exitCode = exited ? process.ExitCode : 0;
            }
            catch (InvalidOperationException)
            {
                exited = true;
                exitCode = -1;
            }

            if (!exited)
            {
                SetState(XrayProcessState.Running);
                EmitLog($"[xray] Xray process is running (PID: {process.Id}).");
            }
            else
            {
                SetState(XrayProcessState.Error);
                EmitLog($"[xray] ERROR: Xray exited unexpectedly during startup. Exit code: {exitCode}");
                throw new InvalidOperationException(
                    $"Xray exited during startup with code {exitCode}. Check logs for details.");
            }
        }
        catch (OperationCanceledException)
        {
            SetState(XrayProcessState.Stopping);
            MarkStopRequested();
            EmitLog("[xray] Startup was cancelled.");
            await KillProcessAsync();
            SetState(XrayProcessState.Stopped);
            throw;
        }
        catch (Exception ex)
        {
            SetState(XrayProcessState.Error);
            EmitLog($"[xray] ERROR during startup: {ex.Message}");
            await KillProcessAsync();
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        XrayProcessState currentState;
        lock (_lock)
        {
            currentState = _state;
        }

        if (currentState == XrayProcessState.Stopped || currentState == XrayProcessState.Error)
        {
            EmitLog("[xray] Stop requested but process is not running. No action needed.");
            return;
        }

        SetState(XrayProcessState.Stopping);
        MarkStopRequested();
        EmitLog("[xray] Stopping xray process...");

        try
        {
            await KillProcessAsync();
        }
        catch (Exception ex)
        {
            EmitLog($"[xray] ERROR during stop: {ex.Message}");
        }
        finally
        {
            SetState(XrayProcessState.Stopped);
            EmitLog("[xray] Xray process stopped.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        EmitLog("[xray] Disposing XrayProcessService...");
        await StopAsync(CancellationToken.None);
    }

    private static string ResolveXrayExecutable(string? toolsDirectory)
    {
        if (!string.IsNullOrWhiteSpace(toolsDirectory))
        {
            return Path.Combine(toolsDirectory, XrayExecutableName);
        }

        return Path.Combine(AppContext.BaseDirectory, DefaultToolsRelativePath, XrayExecutableName);
    }

    private void StreamOutput(TextReader reader, string prefix)
    {
        var lineBuffer = new StringBuilder();

        try
        {
            var buffer = new char[1024];
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var index = 0; index < read; index++)
                {
                    var character = buffer[index];

                    if (character == '\r')
                    {
                        continue;
                    }

                    if (character == '\n')
                    {
                        FlushLogLine(lineBuffer, prefix);
                        continue;
                    }

                    lineBuffer.Append(character);
                }
            }

            FlushLogLine(lineBuffer, prefix);
        }
        catch (ObjectDisposedException)
        {
            // Stream was disposed during reading; expected during shutdown.
        }
        catch (Exception ex)
        {
            EmitLog($"{prefix} ERROR reading stream: {ex.Message}");
        }
    }

    private async Task KillProcessAsync()
    {
        Process? proc;
        lock (_lock)
        {
            proc = _process;
            _process = null;
        }

        if (proc is null)
        {
            return;
        }

        if (proc.HasExited)
        {
            try
            {
                proc.Dispose();
            }
            catch
            {
                // Already disposed.
            }

            return;
        }

        try
        {
            proc.Kill(entireProcessTree: true);
            await proc.WaitForExitAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (Exception ex)
        {
            EmitLog($"[xray] ERROR killing process: {ex.Message}");
        }
        finally
        {
            try
            {
                proc.Dispose();
            }
            catch
            {
                // Already disposed.
            }
        }
    }

    private void OnProcessExited(Process process, CancellationTokenSource linkedCts)
    {
        _ = Task.Run(() =>
        {
            try
            {
                bool stopWasRequested;
                lock (_lock)
                {
                    stopWasRequested = _stopRequested || _state == XrayProcessState.Stopping;

                    if (_process == process)
                    {
                        _process = null;
                    }

                    if (stopWasRequested)
                    {
                        _stopRequested = false;
                    }
                }

                int exitCode;
                try
                {
                    exitCode = process.ExitCode;
                }
                catch
                {
                    exitCode = -1;
                }

                if (stopWasRequested)
                {
                    EmitLog($"[xray] Xray process exited (exit code: {exitCode}).");
                }
                else
                {
                    SetState(XrayProcessState.Error);
                    EmitLog($"[xray] Xray process exited unexpectedly (exit code: {exitCode}).");
                }
            }
            finally
            {
                try
                {
                    process.Dispose();
                }
                catch
                {
                    // Already disposed or invalid.
                }

                linkedCts.Dispose();
            }
        });
    }

    private void MarkStopRequested()
    {
        lock (_lock)
        {
            _stopRequested = true;
        }
    }

    private void FlushLogLine(StringBuilder lineBuffer, string prefix)
    {
        if (lineBuffer.Length == 0)
        {
            return;
        }

        EmitLog($"{prefix} {lineBuffer}");
        lineBuffer.Clear();
    }

    private void SetState(XrayProcessState newState)
    {
        lock (_lock)
        {
            _state = newState;
        }

        StateChanged?.Invoke(newState);
    }

    private void EmitLog(string message)
    {
        LogLineReceived?.Invoke(message);
    }
}
